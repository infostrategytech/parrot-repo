using Parrot.Domain.Entities;

namespace Parrot.Application.Payments;

/// <summary>
/// What an order's state is called to an agent, and what the agent may tell the customer about it. Shared by
/// get_payment_status and the payment.events topic, so the agent hears the same thing whichever way it finds out.
/// </summary>
public static class PaymentStatusWords
{
    public static (string Word, string Guidance) For(PaymentOrderStatus status) => status switch
    {
        // Before or after they press Pay on the checkout, the agent's answer is the same: not paid yet.
        PaymentOrderStatus.AwaitingCheckout => ("awaiting_payment", "No payment has arrived yet. If the customer lost the link, send checkout_url again. Don't say it's paid."),
        PaymentOrderStatus.Creating => ("awaiting_payment", "The customer pressed Pay and the payment page is opening. Don't say it's paid."),
        PaymentOrderStatus.Pending => ("awaiting_payment", "No payment has arrived yet. If the customer says they've paid, tell them it can take a few minutes to come through and that the business will confirm. Don't say it's paid."),
        PaymentOrderStatus.Paid => ("paid", "The payment arrived. Thank the customer; the business will be in touch about delivery."),
        PaymentOrderStatus.PaidOutOfStock => ("paid_needs_attention", "The payment arrived, but some items had sold out by then. Tell the customer the business will contact them to sort it out. Don't promise a refund or delivery."),
        PaymentOrderStatus.NeedsAttention => ("paid_needs_attention", "A payment arrived that doesn't match the order. Tell the customer the business will check it and get back to them."),
        PaymentOrderStatus.Expired => ("expired", "The checkout's time ran out unpaid and the items were let go. If the customer still wants them, check get_prices and call create_cart again."),
        PaymentOrderStatus.Cancelled => ("replaced", "A newer cart replaced this one. Send the newer checkout link."),
        _ => ("not_sent", "This checkout couldn't be made or paid. Make a new one if the customer still wants the items."),
    };
}
