namespace Parrot.Domain.Entities;

/// <summary>Where a payment order has got to.</summary>
public enum PaymentOrderStatus
{
    /// <summary>Pay was pressed: the payment link is being made.</summary>
    Creating,

    /// <summary>The agent sent the checkout; the customer hasn't pressed Pay yet.</summary>
    AwaitingCheckout,

    /// <summary>The customer pressed Pay and has the payment link; no payment has been recorded yet.</summary>
    Pending,

    /// <summary>The checkout or its payment link couldn't be made. Nothing can be paid.</summary>
    Failed,

    /// <summary>A newer checkout for the same conversation replaced it.</summary>
    Cancelled,

    /// <summary>Its time ran out unpaid; the stock held for it was let go.</summary>
    Expired,

    /// <summary>Paid in full, and the stock taken off.</summary>
    Paid,

    /// <summary>Paid in full after its hold ran out, and some of the stock had gone to someone else.</summary>
    PaidOutOfStock,

    /// <summary>A payment arrived that doesn't match the order, such as the wrong amount. The business has to look.</summary>
    NeedsAttention,
}

/// <summary>
/// Which part of what the customer owes an order asks for. Most orders are Full. A Deposit order charges the
/// deposits the business's payment rules set on its items (and the whole price of any item that has no deposit);
/// once it's paid, a Rest order for what's left is made, linked to it by <see cref="PaymentOrder.ParentOrderId"/>.
/// Each part is an order of its own, so every payment is still one payment for one order's exact amount.
/// </summary>
public enum PaymentInstalment
{
    Full,
    Deposit,
    Rest,
}

/// <summary>
/// What an agent asked a customer to pay for: a checkout, priced from the live catalog when the
/// agent made it and again when the customer presses Pay. The prices are copied in, so a later
/// price change never rewrites an order once it's being paid.
/// Amounts are kept in the currency's smallest unit (kobo), the unit the payment
/// provider takes, so nothing is rounded twice.
/// </summary>
public class PaymentOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The workspace it belongs to. Every lookup is scoped by it.</summary>
    public required string WorkspaceId { get; set; }

    /// <summary>The agent that made the link, as Omni names it (agt_…); null when the agent didn't say. A note only: agents live in Omni, not here.</summary>
    public string? AgentId { get; set; }

    /// <summary>The conversation it was made in: the connection and the customer's sender id.</summary>
    public Guid ConnectionId { get; set; }

    public required string CustomerSender { get; set; }

    public string? CustomerName { get; set; }

    public string? CustomerEmail { get; set; }

    public string? CustomerPhone { get; set; }

    /// <summary>The agent's note for the business, such as where to deliver. Never sent to the provider.</summary>
    public string? Note { get; set; }

    /// <summary>
    /// The reference the provider is given and sends back with the payment: random, so no
    /// one can guess another order's, and used once.
    /// </summary>
    public required string Reference { get; set; }

    /// <summary>
    /// The short code in the checkout link (/pay/{code}): random, so no one can guess another order's, and unique
    /// across workspaces, so the link finds its order on its own. Made with the order; null only for an order saved
    /// before codes existed and missed by the migration, whose link stays the long signed one.
    /// </summary>
    public string? LinkCode { get; set; } = CheckoutLinkCodes.New();

    /// <summary>The agent's key for this request: the same key returns this order rather than a second one.</summary>
    public required string IdempotencyKey { get; set; }

    /// <summary>
    /// The agent's key for the last change made to the cart (add_to_cart, remove_from_cart, create_cart on an open cart):
    /// the same change sent again finds it here and changes nothing more, so a retried "add 2" never adds 4.
    /// </summary>
    public string? LastChangeKey { get; set; }

    public PaymentOrderStatus Status { get; set; } = PaymentOrderStatus.Creating;

    /// <summary>ISO 4217, e.g. NGN.</summary>
    public required string Currency { get; set; }

    /// <summary>The amount to pay, in the currency's smallest unit (kobo): the agent's quote until Pay is pressed, then what the customer agreed to.</summary>
    public long TotalMinor { get; set; }

    /// <summary>The total the agent quoted, in kobo, kept so the checkout can show what changed.</summary>
    public long QuotedTotalMinor { get; set; }

    /// <summary>When the stock was kept aside, as the workspace's settings said when the checkout was made.</summary>
    public CheckoutHoldMode HoldMode { get; set; } = CheckoutHoldMode.AtPay;

    /// <summary>Until when the checkout link can be used to start paying.</summary>
    public DateTime? CheckoutExpiresAt { get; set; }

    /// <summary>When the customer pressed Pay and the payment link was made.</summary>
    public DateTime? PaymentStartedAt { get; set; }

    public List<PaymentOrderLine> Lines { get; set; } = [];

    /// <summary>The payment provider, e.g. accelerate.</summary>
    public required string Provider { get; set; }

    /// <summary>The provider's id for the payment session.</summary>
    public string? ProviderSessionId { get; set; }

    /// <summary>The link the customer pays at.</summary>
    public string? PaymentUrl { get; set; }

    /// <summary>Why the link couldn't be made, for the business and support. Not shown to customers.</summary>
    public string? FailureReason { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When the order lapses unpaid: the checkout's expiry until Pay is pressed, then the payment
    /// link's. The sweep expires it then and lets any stock kept for it go.
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>When the payment arrived.</summary>
    public DateTime? PaidAt { get; set; }

    /// <summary>What the provider says was paid, in kobo.</summary>
    public long? PaidMinor { get; set; }

    /// <summary>The provider's id for the payment, so the same payment is never recorded twice.</summary>
    public string? ProviderTransactionId { get; set; }

    /// <summary>What the business should look at: a late payment, a short line, a wrong amount.</summary>
    public string? AttentionReason { get; set; }

    /// <summary>Which part of the order this asks for: all of it, a deposit, or the rest after a deposit.</summary>
    public PaymentInstalment Instalment { get; set; } = PaymentInstalment.Full;

    /// <summary>
    /// For a deposit or a rest: the whole order's price, in kobo, of which <see cref="TotalMinor"/> is this part.
    /// Null for an order paid in full.
    /// </summary>
    public long? AgreedTotalMinor { get; set; }

    /// <summary>For a rest: the deposit order it follows. Null otherwise.</summary>
    public Guid? ParentOrderId { get; set; }

    /// <summary>
    /// For a deposit: how many days before the appointment the rest is due (0 on the day), the most any of its
    /// services asks. Null when none of them is a service: a made-to-order item's rest is due before it's sent or collected.
    /// </summary>
    public int? RestDaysBefore { get; set; }

    /// <summary>The booking the order is for, from create_appointment, when the agent named one.</summary>
    public Guid? AppointmentId { get; set; }

    /// <summary>When the booked appointment starts, so the rest's due date can be worked out.</summary>
    public DateTime? AppointmentAt { get; set; }

    /// <summary>For a deposit (and its rest): when the rest is due. Null when it isn't known: no appointment, or a made-to-order item.</summary>
    public DateTime? RestDueAt { get; set; }

    /// <summary>For a deposit: when the customer was asked for the rest (payment.rest_due). Null until then.</summary>
    public DateTime? RestRequestedAt { get; set; }

    /// <summary>
    /// For a checkout with a booking create_appointment made: the latest the checkout stays open for it, counted from when
    /// the booking first came with the cart (the workspace's booking hold). Changing the cart never moves it. Once the
    /// order runs out unpaid the booking is cancelled, so the slot goes back. Null when no slot is held for the order.
    /// </summary>
    public DateTime? SlotHeldUntil { get; set; }

    /// <summary>When the expiry sweep dealt with the held slot of this order, once it ran out unpaid: cancelled, or found gone.</summary>
    public DateTime? SlotReleasedAt { get; set; }

    /// <summary>For a deposit: what's left to pay after it, in kobo. 0 for any other order.</summary>
    public long RemainingMinor => Instalment == PaymentInstalment.Deposit && AgreedTotalMinor is { } agreed ? Math.Max(0, agreed - TotalMinor) : 0;

    /// <summary>When a rest is due, from the appointment and the days before it the business set.</summary>
    public static DateTime? RestDue(DateTime? appointmentAt, int? daysBefore) =>
        appointmentAt is { } at && daysBefore is { } days ? at.AddDays(-days) : null;

    /// <summary>Whether a payment has been recorded for it. Once it has, no other payment or sweep changes it.</summary>
    public bool IsPaid => PaidAt is not null;
}

/// <summary>
/// A line of the order. QuotedUnitPriceMinor is what the agent quoted; UnitPriceMinor what's being paid.
/// DepositUnitMinor is set on a deposit order's line that's paid by deposit: what's paid now for each one, from the
/// business's rule at today's price (QuotedDepositUnitMinor at the quoted one). Null when the line is paid in full.
/// </summary>
public sealed record PaymentOrderLine(
    Guid ProductId,
    Guid? VariantId,
    string Name,
    string? VariantName,
    int Quantity,
    long UnitPriceMinor,
    long LineTotalMinor,
    long? QuotedUnitPriceMinor = null,
    long? DepositUnitMinor = null,
    long? QuotedDepositUnitMinor = null)
{
    /// <summary>The agent's quote; for lines saved before quotes were kept, the price itself.</summary>
    public long QuotedUnitMinor => QuotedUnitPriceMinor ?? UnitPriceMinor;

    /// <summary>What's paid now for the line: its deposits, or its whole price.</summary>
    public long PayNowMinor => DepositUnitMinor is { } deposit ? deposit * Quantity : LineTotalMinor;

    /// <summary>What the agent's quote asked now for the line.</summary>
    public long QuotedPayNowMinor => (QuotedDepositUnitMinor ?? DepositUnitMinor ?? QuotedUnitMinor) * Quantity;
}
