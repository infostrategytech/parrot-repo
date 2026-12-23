using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Parrot.Application.Messaging;
using Parrot.Domain.Entities;

namespace Parrot.Application.Payments;

/// <summary>What Accelerate sends when a payment link is paid.</summary>
public sealed record AccelerateWebhook(
    [property: JsonPropertyName("eventName")] string? EventName,
    [property: JsonPropertyName("data")] AccelerateWebhookData? Data,
    [property: JsonPropertyName("channel")] string? Channel,
    [property: JsonPropertyName("eventId")] string? EventId,
    [property: JsonPropertyName("hash")] string? Hash);

public sealed record AccelerateWebhookData(
    [property: JsonPropertyName("transactionId")] string? TransactionId,
    [property: JsonPropertyName("merchantReference")] string? MerchantReference,
    [property: JsonPropertyName("amount")] string? Amount,
    [property: JsonPropertyName("date")] string? Date);

/// <summary>What became of a webhook, which decides what Accelerate is answered.</summary>
public enum WebhookOutcome
{
    /// <summary>The payment was recorded.</summary>
    Recorded,

    /// <summary>Already recorded: a resend.</summary>
    Duplicate,

    /// <summary>Not for us, or not about an order we know. Answered 200 so it isn't resent; logged.</summary>
    Ignored,

    /// <summary>The signature doesn't match: not from Accelerate. Answered 401.</summary>
    BadSignature,

    /// <summary>Couldn't be recorded now (the catalog is down). Answered 503, so Accelerate sends it again.</summary>
    TryAgain,
}

/// <summary>An order as the agent may describe it to the customer.</summary>
public sealed record PaymentStatusResult(
    Guid OrderId,
    string Status,
    decimal Total,
    string Currency,
    string? PaymentUrl,
    string? CheckoutUrl,
    DateTime? ExpiresAt,
    DateTime? PaidAt,
    [property: JsonPropertyName("for_the_agent")] string Guidance);

/// <summary>
/// An unpaid order the customer may still have paid, for the business to check against Accelerate and mark paid.
/// State is waiting (the payment link is open), expired (it ran out) or replaced (a newer cart took its place).
/// </summary>
public sealed record UnconfirmedPayment(
    Guid OrderId,
    string? CustomerName,
    string Items,
    decimal Total,
    string Currency,
    string State,
    string Reference,
    DateTime CreatedAt,
    DateTime? PaymentStartedAt);

/// <summary>What asking Accelerate about a payment found: Paid once it's recorded, and a message to show.</summary>
public sealed record PaymentConfirmation(bool Paid, string Message);

/// <summary>Tells the business about a paid order, or one that needs a look.</summary>
public interface IPaymentNotifier
{
    Task PaidAsync(PaymentOrder order, CancellationToken ct);

    /// <summary>The customer was asked for the rest of a deposit (payment.rest_due went out).</summary>
    Task RestRequestedAsync(PaymentOrder deposit, DateTime at, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Records payments and lets unpaid orders go. A payment counts only from a webhook signed with
/// the platform's client secret, whose event id is the order's reference, for the order's exact
/// amount. The signature covers the event id alone, so tying it to the reference is what stops
/// a real webhook being replayed against another order; the amount check stops one for less.
/// </summary>
public sealed partial class PaymentConfirmationService(
    IPaymentOrderRepository orders,
    ICatalogStockClient stock,
    IPaymentNotifier notifier,
    IPaymentProvider provider,
    CheckoutLinks links,
    IOptions<PaymentSettings> settings,
    TimeProvider clock,
    ILogger<PaymentConfirmationService> logger,
    IPaymentConversationLookup? conversations = null,
    OrderActivity? activity = null,
    IBookingSlots? slots = null)
{
    public const string PaymentSuccess = "payment.success";

    /// <summary>How long an order may stay half made (saved, link not yet stored) before the sweep fails it.</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(10);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Whether <paramref name="hash"/> is Accelerate's HMAC-SHA512 of the event id with the webhook secret.</summary>
    public bool IsSigned(string? eventId, string? hash) => IsSignedWith(settings.Value.Accelerate.SigningSecret, eventId, hash);

    private static bool IsSignedWith(string? secret, string? eventId, string? hash)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(eventId) || string.IsNullOrEmpty(hash))
        {
            return false;
        }

        byte[] expected = HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(eventId));
        byte[] given;
        try
        {
            given = Convert.FromHexString(hash.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>
    /// For the log of a refused webhook: which of the account's keys the hash was made with, if any, so a wrong
    /// WebhookSecret setting shows as one. Names the key, never its value; a match here still doesn't let it in.
    /// </summary>
    public string SignedWith(string? eventId, string? hash, string? reference = null)
    {
        AccelerateSettings keys = settings.Value.Accelerate;
        if (string.IsNullOrEmpty(hash)) return "no hash sent";
        if (string.IsNullOrEmpty(eventId)) return "no event id sent";
        if (string.IsNullOrEmpty(keys.SigningSecret)) return "no WebhookSecret set";
        if (!string.IsNullOrEmpty(keys.WebhookSecret) && IsSignedWith(keys.ClientSecret, eventId, hash)) return "the ClientSecret (set WebhookSecret to it)";
        if (IsSignedWith(keys.SecretKey, eventId, hash)) return "the SecretKey (set WebhookSecret to it)";
        if (IsSignedWith(keys.PublicKey, eventId, hash)) return "the PublicKey (set WebhookSecret to it)";

        // The docs say the event id is signed; should Accelerate sign the reference instead, say with which key.
        foreach ((string name, string? key) in new[]
                 {
                     ("WebhookSecret", keys.WebhookSecret), ("ClientSecret", keys.ClientSecret), ("SecretKey", keys.SecretKey), ("PublicKey", keys.PublicKey),
                 })
        {
            if (!string.IsNullOrEmpty(reference) && IsSignedWith(key, reference, hash)) return $"the {name}, over the reference rather than the event id";
        }

        return hash.Trim().Length != 128 ? $"not an HMAC-SHA512 hex hash ({hash.Trim().Length} characters)" : "none of the configured keys";
    }

    /// <summary>
    /// A webhook is trusted as it stands only when its hash checks out and its event id is our reference, since the hash
    /// covers the event id alone. Any other webhook about one of our orders (a hash made with a secret we don't hold, or
    /// a transfer whose event id is Accelerate's own transaction id) is only a prompt: Accelerate is asked, with our
    /// own token, whether the order was paid, and it's recorded only if Accelerate says so. Nothing in such a webhook's
    /// body is believed.
    /// </summary>
    public async Task<WebhookOutcome> HandleAsync(AccelerateWebhook webhook, string? headerHash, CancellationToken ct)
    {
        string? hash = headerHash ?? webhook.Hash;
        string? reference = webhook.Data?.MerchantReference;
        bool signed = IsSigned(webhook.EventId, hash);
        if (!signed)
        {
            // Everything but secrets, so a refusal can be traced to the key or the payload without another delivery.
            logger.LogWarning("Accelerate webhook refused: bad signature. EventId={EventId} Event={EventName} Channel={Channel} Reference={Reference} "
                + "Amount={Amount} TransactionId={TransactionId} HashFrom={HashFrom} SignedWith={SignedWith}",
                webhook.EventId, webhook.EventName, webhook.Channel, reference, webhook.Data?.Amount, webhook.Data?.TransactionId,
                headerHash is not null ? "header" : webhook.Hash is not null ? "body" : "none", SignedWith(webhook.EventId, hash, reference));
        }

        if (webhook.EventName != PaymentSuccess)
        {
            logger.LogInformation("Accelerate webhook ignored: event {EventName}. EventId={EventId}", webhook.EventName, webhook.EventId);
            return signed ? WebhookOutcome.Ignored : WebhookOutcome.BadSignature;
        }

        if (signed && !string.IsNullOrEmpty(reference) && reference == webhook.EventId)
        {
            if (!TryKobo(webhook.Data!.Amount, out long paid))
            {
                logger.LogWarning("Accelerate webhook ignored: unreadable amount {Amount}. Reference={Reference}", webhook.Data.Amount, reference);
                return WebhookOutcome.Ignored;
            }

            return await RecordAsync(() => orders.FindByReferenceAsync(reference, ct), reference, paid, webhook.Data.TransactionId, PaymentConfirmedVia.Webhook, ct);
        }

        WebhookOutcome refused = signed ? WebhookOutcome.Ignored : WebhookOutcome.BadSignature;
        PaymentOrder? order = reference is not null && OrderKey().Match(reference) is { Success: true } key && key.Groups["ref"].Value == reference
            ? await orders.FindByReferenceAsync(reference, ct)
            : null;
        if (order is null)
        {
            logger.LogWarning("Accelerate webhook ignored: it names no order of ours. EventId={EventId} Reference={Reference}", webhook.EventId, reference);
            return refused;
        }

        if (order.IsPaid)
        {
            return WebhookOutcome.Duplicate;
        }

        if (!CanConfirm(order))
        {
            logger.LogWarning("Accelerate webhook ignored: the order never got a payment link. Order={Order} Status={Status}", order.Id, order.Status);
            return refused;
        }

        PaymentConfirmation checkedWithAccelerate;
        try
        {
            checkedWithAccelerate = await CheckAsync(order, PaymentConfirmedVia.Webhook, ct);
        }
        catch (CheckoutUnavailableException)
        {
            // Answered 503, so Accelerate sends it again and it's asked about then.
            return WebhookOutcome.TryAgain;
        }

        logger.LogInformation("Accelerate webhook checked with Accelerate. Order={Order} Signed={Signed} Paid={Paid}", order.Id, signed, checkedWithAccelerate.Paid);
        return checkedWithAccelerate.Paid ? WebhookOutcome.Recorded : refused;
    }

    /// <summary>
    /// The business asks for an order's payment to be confirmed: Accelerate's webhook never came (or was refused).
    /// Accelerate is asked; only when it says the money arrived is the payment recorded, as its webhook would have
    /// been: the wallet credited with what Accelerate says was paid, the stock taken off and the business told
    /// (an Order task). Only an order that got as far as a payment link can be confirmed.
    /// </summary>
    /// <exception cref="CheckoutNotFoundException">No such order in the workspace.</exception>
    /// <exception cref="CheckoutRefusedException">The order never got a payment link.</exception>
    /// <exception cref="CheckoutUnavailableException">Accelerate couldn't be asked, or the stock couldn't be updated.</exception>
    public async Task<PaymentConfirmation> ConfirmAsync(string workspaceId, Guid orderId, string userId, CancellationToken ct)
    {
        PaymentOrder order = await orders.FindAsync(workspaceId, orderId, ct) ?? throw new CheckoutNotFoundException();
        if (!order.IsPaid && !CanConfirm(order))
        {
            throw new CheckoutRefusedException("This order never got a payment link, so it can't have been paid through one.");
        }

        logger.LogInformation("Payment check asked for from the dashboard. Workspace={Workspace} Order={Order} By={By}", workspaceId, orderId, userId);
        return await CheckAsync(order, PaymentConfirmedVia.Dashboard, ct, userId);
    }

    /// <summary>
    /// The customer, back on their checkout, says they've paid: the same check as <see cref="ConfirmAsync"/>, for the
    /// order their link names. An order that never reached the payment page has nothing to ask about.
    /// </summary>
    /// <exception cref="CheckoutNotFoundException">The link isn't valid.</exception>
    /// <exception cref="CheckoutUnavailableException">Accelerate couldn't be asked, or the stock couldn't be updated.</exception>
    public async Task<PaymentConfirmation> CheckFromCheckoutAsync(string token, CancellationToken ct)
    {
        PaymentOrder order = await links.FindAsync(token, orders, ct) ?? throw new CheckoutNotFoundException();
        return order.IsPaid || CanConfirm(order) ? await CheckAsync(order, PaymentConfirmedVia.Checkout, ct) : new PaymentConfirmation(false, NotPaidYet);
    }

    private const string NotPaidYet = "Accelerate hasn't received this payment yet.";

    private async Task<PaymentConfirmation> CheckAsync(PaymentOrder order, PaymentConfirmedVia via, CancellationToken ct, string? byUserId = null)
    {
        if (order.IsPaid)
        {
            return new PaymentConfirmation(true, "This payment is already recorded.");
        }

        PaymentCheck check;
        try
        {
            check = await provider.CheckAsync(order.Reference, order.TotalMinor, ct);
        }
        catch (PaymentProviderException ex)
        {
            logger.LogWarning("Payment check failed: Accelerate couldn't be asked. Order={Order} Reason={Reason}", order.Id, ex.Message);
            throw new CheckoutUnavailableException("We couldn't reach Accelerate to check this payment. Try again in a minute.");
        }

        if (!check.Paid || check.PaidMinor is not { } paid)
        {
            logger.LogInformation("Payment check: not paid. Order={Order} State={State}", order.Id, check.State);
            return new PaymentConfirmation(false, NotPaidYet);
        }

        WebhookOutcome outcome = await RecordAsync(() => orders.FindAsync(order.WorkspaceId, order.Id, ct), order.Reference, paid, check.TransactionId, via, ct, byUserId);
        return outcome switch
        {
            WebhookOutcome.TryAgain => throw new CheckoutUnavailableException("Accelerate confirmed the payment, but it couldn't be recorded just now. Try again in a minute."),
            WebhookOutcome.Ignored => new PaymentConfirmation(false, NotPaidYet),
            _ => new PaymentConfirmation(true, paid == order.TotalMinor
                ? "Accelerate confirmed the payment. It's in your wallet."
                : $"Accelerate confirmed a payment of {Naira(paid)}, which isn't the order's total. It's in your wallet, and the order is marked for a look."),
        };
    }

    /// <summary>How far back the dashboard looks for payments to confirm.</summary>
    public static readonly TimeSpan UnconfirmedWindow = TimeSpan.FromDays(30);

    /// <summary>The workspace's orders from the last 30 days that got a payment link and were never recorded paid, newest first.</summary>
    public async Task<IReadOnlyList<UnconfirmedPayment>> ListUnconfirmedAsync(string workspaceId, CancellationToken ct)
    {
        IReadOnlyList<PaymentOrder> unpaid = await orders.ListUnconfirmedAsync(workspaceId, Now - UnconfirmedWindow, 50, ct);
        return unpaid.Select(o => new UnconfirmedPayment(o.Id, o.CustomerName,
            string.Join(", ", o.Lines.Select(l => $"{l.Quantity} x {(l.VariantName is null ? l.Name : $"{l.Name} ({l.VariantName})")}")),
            CheckoutService.FromMinor(o.TotalMinor), o.Currency,
            o.Status switch
            {
                PaymentOrderStatus.Pending when o.ExpiresAt > Now => "waiting",
                PaymentOrderStatus.Cancelled => "replaced",
                _ => "expired",
            },
            o.Reference, o.CreatedAt, o.PaymentStartedAt)).ToList();
    }

    /// <summary>An unpaid order the customer could have paid: it has a payment link, whether or not it has since run out or been replaced.</summary>
    public static bool CanConfirm(PaymentOrder order) =>
        !order.IsPaid && order.PaymentUrl is not null
        && order.Status is PaymentOrderStatus.Pending or PaymentOrderStatus.Expired or PaymentOrderStatus.Cancelled;

    /// <summary>
    /// Records a payment Accelerate told us about (its webhook, or its answer when asked) on the order
    /// <paramref name="find"/> reads. The sweep may expire the order meanwhile: whoever saves first wins, and the
    /// other tries again.
    /// </summary>
    private async Task<WebhookOutcome> RecordAsync(
        Func<Task<PaymentOrder?>> find, string reference, long paid, string? transactionId, PaymentConfirmedVia via, CancellationToken ct,
        string? byUserId = null)
    {
        PaymentConversation? conversation = null;
        bool lookedUp = false;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            PaymentOrder? order = await find();
            if (order is null)
            {
                logger.LogWarning("Payment not recorded: no such order. Reference={Reference}", reference);
                return WebhookOutcome.Ignored;
            }

            if (order.IsPaid)
            {
                return WebhookOutcome.Duplicate;
            }

            PaymentOrderStatus before = order.Status;
            order.PaidAt = Now;
            order.PaidMinor = paid;
            order.ProviderTransactionId = transactionId;
            order.UpdatedAt = Now;

            string? late = before switch
            {
                PaymentOrderStatus.Pending => null,
                PaymentOrderStatus.Expired when order.SlotReleasedAt is not null =>
                    "Paid after the checkout ran out, and its booked slot had been let go: book the customer again, or refund them.",
                PaymentOrderStatus.Expired => "Paid after the link's time ran out.",
                PaymentOrderStatus.Cancelled => "Paid on an older link that a newer one had replaced.",
                _ => $"Paid while the order was {before}.",
            };

            if (paid != order.TotalMinor)
            {
                // Paid, but not what was asked: the business decides. The stock stays as it is.
                order.Status = PaymentOrderStatus.NeedsAttention;
                order.AttentionReason = order.Instalment switch
                {
                    PaymentInstalment.Deposit => $"The customer paid {Naira(paid)}, but the deposit is {Naira(order.TotalMinor)}.",
                    PaymentInstalment.Rest => $"The customer paid {Naira(paid)}, but the rest is {Naira(order.TotalMinor)}.",
                    _ => $"The customer paid {Naira(paid)}, but the order is {Naira(order.TotalMinor)}.",
                };
            }
            else if (order.Instalment == PaymentInstalment.Rest)
            {
                // The deposit settled the stock; the rest only pays what's left.
                order.Status = PaymentOrderStatus.Paid;
                order.AttentionReason = late;
            }
            else
            {
                IReadOnlyList<StockLine> shortLines;
                string? notHeld = null;
                try
                {
                    // Nothing was kept aside for this order (the workspace holds no stock), so its stock is found
                    // now and taken off with the rest. A retried webhook finds the same hold, never a second one.
                    if (order.HoldMode == CheckoutHoldMode.Never)
                    {
                        try
                        {
                            await stock.HoldAsync(order.WorkspaceId, order.Reference, Now.AddMinutes(10),
                                order.Lines.Select(l => new StockLine(l.ProductId, l.VariantId, l.Quantity)).ToArray(), ct);
                        }
                        catch (StockShortException ex)
                        {
                            notHeld = ex.Message;
                        }
                    }

                    shortLines = notHeld is null ? await stock.CommitAsync(order.WorkspaceId, order.Reference, ct) : [];
                }
                catch (CatalogStockUnavailableException ex)
                {
                    logger.LogError("Payment not recorded yet: the catalog can't take the stock off. Order={Order} Reason={Reason}", order.Id, ex.Message);
                    return WebhookOutcome.TryAgain;
                }

                if (notHeld is not null)
                {
                    order.Status = PaymentOrderStatus.PaidOutOfStock;
                    order.AttentionReason = $"{late} Paid, but not enough was left: {notHeld} Refund or arrange it with the customer.".Trim();
                }
                else if (shortLines.Count > 0)
                {
                    order.Status = PaymentOrderStatus.PaidOutOfStock;
                    string missing = string.Join(", ", shortLines.Select(s => $"{s.Quantity} x {NameOf(order, s)}"));
                    order.AttentionReason = $"{late} Out of stock by then: {missing}. Refund or arrange it with the customer.".Trim();
                }
                else
                {
                    order.Status = PaymentOrderStatus.Paid;
                    order.AttentionReason = late;
                }
            }

            // Whatever the order's state, the money arrived: the business's wallet gets what was paid.
            WalletTransaction credit = CreditFor(order, paid);

            // The agent hears about it through payment.events, queued with the payment itself.
            if (!lookedUp)
            {
                conversation = await FindConversationAsync(order, ct);
                lookedUp = true;
            }

            // A deposit paid as asked gets its rest straight away, so the customer can be sent its link while the chat is open.
            PaymentOrder? rest = order is { Instalment: PaymentInstalment.Deposit, Status: PaymentOrderStatus.Paid, RemainingMinor: > 0 }
                ? Instalments.RestFor(order, Now)
                : null;
            PaymentEventMessage paymentEvent = PaymentEvents.ConfirmedMessage(order, via, conversation, Now, InboundMessagePublisher.CurrentCorrelationId(),
                rest is not null && links.IsConfigured ? links.For(rest) : null);
            if (await orders.TryRecordPaymentAsync(order, before, credit, PaymentEvents.ToOutbox(paymentEvent, Now), ct, rest))
            {
                logger.LogInformation("Payment recorded. Workspace={Workspace} Order={Order} Status={Status} PaidMinor={Paid} Transaction={Transaction} WalletBalanceMinor={Balance} Via={Via} EventId={EventId}",
                    order.WorkspaceId, order.Id, order.Status, paid, order.ProviderTransactionId, credit.BalanceAfterMinor, via, paymentEvent.EventId);
                await NotifyQuietlyAsync(order);
                if (activity is not null)
                {
                    await activity.PaidAsync(order, paid, via, byUserId, CancellationToken.None);
                }

                return WebhookOutcome.Recorded;
            }
        }

        logger.LogError("Payment not recorded: the order kept changing. Reference={Reference}", reference);
        return WebhookOutcome.TryAgain;
    }


    /// <summary>How long before a rest is due the customer is asked for it: a rest due on the day is asked for the day before.</summary>
    public static readonly TimeSpan RestAskedBefore = TimeSpan.FromDays(1);

    /// <summary>
    /// Asks for the rest of every paid deposit falling due within <see cref="RestAskedBefore"/>: payment.rest_due goes to
    /// the agent with the rest's checkout link (a new one when the last ran out unpaid), and the deposit's task says it was
    /// asked for. Once per deposit; a rest paid early is only marked. Nothing is cancelled when a rest isn't paid.
    /// </summary>
    public async Task<int> RequestRestsDueAsync(CancellationToken ct)
    {
        IReadOnlyList<PaymentOrder> due = await orders.ListRestsDueAsync(Now + RestAskedBefore, 50, ct);
        int asked = 0;
        foreach (PaymentOrder deposit in due)
        {
            PaymentOrder? rest = await orders.FindRestAsync(deposit.WorkspaceId, deposit.Id, ct);
            if (rest?.IsPaid == true)
            {
                await orders.TryMarkRestRequestedAsync(deposit, Now, null, null, ct);
                continue;
            }

            // The rest's link is still open (or being paid): send that one. Otherwise a new one for the same amount.
            bool open = rest is { Status: PaymentOrderStatus.AwaitingCheckout or PaymentOrderStatus.Pending or PaymentOrderStatus.Creating } && rest.ExpiresAt > Now;
            PaymentOrder? made = open ? null : Instalments.RestFor(deposit, Now, attempt: rest is null ? 0 : (int)(Now - DateTime.UnixEpoch).TotalMinutes);
            PaymentOrder asking = made ?? rest!;
            PaymentConversation? conversation = await FindConversationAsync(deposit, ct);
            PaymentRestDueMessage message = PaymentEvents.RestDueMessage(deposit, asking, links.IsConfigured ? links.For(asking) : null, conversation, Now,
                InboundMessagePublisher.CurrentCorrelationId());
            if (!await orders.TryMarkRestRequestedAsync(deposit, Now, PaymentEvents.ToOutbox(message, Now), made, ct))
            {
                continue;
            }

            asked++;
            logger.LogInformation("Rest asked for. Workspace={Workspace} Deposit={Deposit} Rest={Rest} RestMinor={Minor} DueAt={Due} NewLink={New} EventId={EventId}",
                deposit.WorkspaceId, deposit.Id, asking.Id, asking.TotalMinor, deposit.RestDueAt, made is not null, message.EventId);
            try
            {
                await notifier.RestRequestedAsync(deposit, Now, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The deposit's task wasn't marked as rest requested. Deposit={Deposit}", deposit.Id);
            }
        }

        return asked;
    }

    /// <summary>Marks open orders (checkout or payment) whose time is up as expired and lets their stock go; fails orders stuck half made.</summary>
    public async Task<int> ExpireDueAsync(CancellationToken ct)
    {
        IReadOnlyList<PaymentOrder> due = await orders.ListDueAsync(Now, Now - StuckAfter, 100, ct);
        int expired = 0;
        foreach (PaymentOrder order in due)
        {
            PaymentOrderStatus before = order.Status;
            order.Status = before is PaymentOrderStatus.Pending or PaymentOrderStatus.AwaitingCheckout ? PaymentOrderStatus.Expired : PaymentOrderStatus.Failed;
            order.FailureReason = before == PaymentOrderStatus.Creating ? "The payment link was never finished." : order.FailureReason;
            order.UpdatedAt = Now;
            if (!await orders.TryUpdateFromAsync(order, before, ct))
            {
                continue;
            }

            expired++;
            if (activity is not null)
            {
                await (order.Status == PaymentOrderStatus.Expired
                    ? activity.ExpiredAsync(order, before, CancellationToken.None)
                    : activity.FailedAsync(order, CancellationToken.None));
            }

            if (order.HoldMode == CheckoutHoldMode.Never)
            {
                continue;
            }

            try
            {
                await stock.ReleaseAsync(order.WorkspaceId, order.Reference, ct);
            }
            catch (CatalogStockUnavailableException ex)
            {
                // The hold runs out by itself; releasing it only tidies up.
                logger.LogWarning("Stock hold not released; it runs out at its time anyway. Order={Order} Reason={Reason}", order.Id, ex.Message);
            }
        }

        if (expired > 0)
        {
            logger.LogInformation("Payment orders expired: {Count}.", expired);
        }

        return expired;
    }

    /// <summary>
    /// Lets go of the slots held for checkouts that ran out unpaid: each booking is cancelled, so the time is free again,
    /// and payment.slot_released tells the agent. A booking another order still wants (paid, or open) is kept. Once per
    /// order; a booking that can't be cancelled is left for the business, with a line in the activity log.
    /// </summary>
    public async Task<int> ReleaseSlotsAsync(CancellationToken ct)
    {
        if (slots is null)
        {
            return 0;
        }

        IReadOnlyList<PaymentOrder> due = await orders.ListSlotsToReleaseAsync(50, ct);
        int released = 0;
        foreach (PaymentOrder order in due)
        {
            Guid booking = order.AppointmentId!.Value;
            if (await orders.IsAppointmentWantedAsync(order.WorkspaceId, booking, order.Id, Now, ct))
            {
                await orders.PassSlotOnAsync(order, ct);
                continue;
            }

            // Marked first, so a payment arriving now finds the slot gone and says so, and no other sweep cancels it too.
            if (!await orders.TryMarkSlotReleasedAsync(order, Now, ct))
            {
                continue;
            }

            SlotRelease release = await slots.ReleaseAsync(order.WorkspaceId, booking, CancellationToken.None);
            if (release.Outcome == SlotReleaseOutcome.AlreadyGone)
            {
                continue;
            }

            bool cancelled = release.Outcome == SlotReleaseOutcome.Released;
            PaymentSlotReleasedMessage message = PaymentEvents.SlotReleasedMessage(order, cancelled, await FindConversationAsync(order, ct), Now,
                InboundMessagePublisher.CurrentCorrelationId());
            await orders.QueueEventAsync(PaymentEvents.ToOutbox(message, Now), CancellationToken.None);
            if (activity is not null)
            {
                await (cancelled
                    ? activity.SlotReleasedAsync(order, order.AppointmentAt is { } at ? $"{at:ddd d MMM, HH:mm} UTC" : null, CancellationToken.None)
                    : activity.SlotNotReleasedAsync(order, release.Problem ?? "The calendar refused.", CancellationToken.None));
            }

            released += cancelled ? 1 : 0;
            logger.LogInformation("Held slot let go. Workspace={Workspace} Order={Order} Event={Booking} Cancelled={Cancelled} Problem={Problem} EventId={EventId}",
                order.WorkspaceId, order.Id, booking, cancelled, release.Problem, message.EventId);
        }

        return released;
    }

    public Task<PaymentStatusResult> GetStatusAsync(string workspaceId, Guid orderId, CancellationToken ct) =>
        GetStatusAsync(workspaceId, orderId.ToString(), ct);

    /// <summary>The order's state, found by its order_id or by its prt_ reference.</summary>
    public async Task<PaymentStatusResult> GetStatusAsync(string workspaceId, string orderIdOrReference, CancellationToken ct)
    {
        // Agents and clients wrap the id in quotes or JSON, so the id is picked out of the text.
        Match key = OrderKey().Match(orderIdOrReference);
        PaymentOrder? found = !key.Success ? null
            : key.Groups["id"].Success ? await orders.FindAsync(workspaceId, Guid.Parse(key.Groups["id"].Value), ct)
            : await orders.FindByReferenceAsync(key.Groups["ref"].Value, ct) is { } byReference && byReference.WorkspaceId == workspaceId ? byReference
            : null;
        if (found is null)
        {
            logger.LogInformation("Payment status asked for an unknown order. Workspace={Workspace} Given={Given}",
                workspaceId, orderIdOrReference.Length > 120 ? orderIdOrReference[..120] : orderIdOrReference);
        }

        PaymentOrder order = found
            ?? throw new CheckoutRefusedException("There's no such order for this business. Pass the order_id create_cart returned (a UUID such as 70c1f69c-3815-40b6-ab11-2ce6b7eb6577).");

        // A checkout or link whose time is up reads as expired straight away, even before the sweep marks it.
        PaymentOrderStatus status = order.Status is PaymentOrderStatus.Pending or PaymentOrderStatus.AwaitingCheckout && order.ExpiresAt <= Now ? PaymentOrderStatus.Expired : order.Status;
        (string word, string guidance) = PaymentStatusWords.For(status);

        return new PaymentStatusResult(order.Id, word, CheckoutService.FromMinor(order.TotalMinor), order.Currency,
            status == PaymentOrderStatus.Pending ? order.PaymentUrl : null,
            status == PaymentOrderStatus.AwaitingCheckout && links.IsConfigured ? links.For(order) : null,
            order.ExpiresAt, order.PaidAt, guidance);
    }

    // The order's conversation, for the event's key and reply window. Never stops a payment being recorded:
    // without it the event still goes, keyed by the order, and the agent finds the chat by connection and sender.
    private async Task<PaymentConversation?> FindConversationAsync(PaymentOrder order, CancellationToken ct)
    {
        if (conversations is null)
        {
            return null;
        }

        try
        {
            return await conversations.FindAsync(order.WorkspaceId, order.ConnectionId, order.CustomerSender, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Payment event goes without its conversation: the lookup failed. Order={Order}", order.Id);
            return null;
        }
    }

    private async Task NotifyQuietlyAsync(PaymentOrder order)
    {
        try
        {
            await notifier.PaidAsync(order, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The business wasn't told about a payment. Order={Order}", order.Id);
        }
    }

    // An order id (UUID) or a reference (prt_ and 32 hex), anywhere in the text.
    [GeneratedRegex(@"(?<id>\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b)|(?<ref>\bprt_[0-9a-f]{32}\b)")]
    private static partial Regex OrderKey();

    /// <summary>Accelerate's naira amount ("1000.00") in kobo.</summary>
    public static bool TryKobo(string? amount, out long kobo)
    {
        kobo = 0;
        if (!decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal naira) || naira <= 0)
        {
            return false;
        }

        kobo = CheckoutService.ToMinor(naira);
        return true;
    }

    /// <summary>The wallet credit for a payment: what was paid, against the order's reference, so it's only ever counted once.</summary>
    internal WalletTransaction CreditFor(PaymentOrder order, long paidMinor)
    {
        string items = string.Join(", ", order.Lines.Select(l => $"{l.Quantity} x {(l.VariantName is null ? l.Name : $"{l.Name} ({l.VariantName})")}"));
        string from = string.IsNullOrWhiteSpace(order.CustomerName) ? "a customer" : order.CustomerName.Trim();
        string description = items.Length == 0 ? $"Payment from {from}" : $"Payment from {from} for {items}";
        return new WalletTransaction
        {
            WorkspaceId = order.WorkspaceId,
            Type = WalletTransactionType.Credit,
            Status = WalletTransactionStatus.Success,
            Kind = WalletTransactionKind.Payment,
            ActionBy = WalletTransaction.AccelerateActor,
            AmountMinor = paidMinor,
            Currency = order.Currency,
            Reference = order.Reference,
            PaymentOrderId = order.Id,
            ProviderTransactionId = order.ProviderTransactionId,
            Description = description.Length > 500 ? description[..497] + "..." : description,
            CreatedAt = Now,
        };
    }

    private static string Naira(long kobo) => $"NGN {CheckoutService.FromMinor(kobo):N2}";

    private static string NameOf(PaymentOrder order, StockLine line)
    {
        PaymentOrderLine? match = order.Lines.FirstOrDefault(l => l.ProductId == line.ProductId && l.VariantId == line.VariantId);
        return match is null ? line.ProductId.ToString() : match.VariantName is null ? match.Name : $"{match.Name} ({match.VariantName})";
    }
}
