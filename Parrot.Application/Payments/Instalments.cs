using Parrot.Domain.Entities;

namespace Parrot.Application.Payments;

/// <summary>
/// A line's payment terms, as get_prices gives them from the business's payment rules: the options the customer may
/// pick from (full, deposit, later), the deposit for one of it at today's price, and when the rest is due.
/// </summary>
/// <param name="Options">What the business accepts for it. Ready-made and digital items are always ["full"].</param>
/// <param name="DepositUnitMinor">The deposit for one, in kobo, when it takes a deposit and has a price.</param>
/// <param name="RestDaysBefore">For a service: how many days before the appointment the rest is due (0 on the day). Null otherwise.</param>
/// <param name="Summary">The business's terms in a line, as get_prices words them.</param>
public sealed record LineTerms(IReadOnlyList<string> Options, long? DepositUnitMinor, int? RestDaysBefore, string? Summary)
{
    public const string Full = "full";
    public const string Deposit = "deposit";
    public const string Later = "later";

    /// <summary>An item with no rule: paid in full, as every item was before payment rules.</summary>
    public static readonly LineTerms PaidInFull = new ([Full], null, null, null);

    public bool Takes(string option) => Options.Contains(option);

    /// <summary>The customer has a choice to make for it: in full, or a deposit.</summary>
    public bool Choice => Takes(Full) && Takes(Deposit);

    /// <summary>The business only takes payment on the day, in person.</summary>
    public bool OnlyLater => Options.Count > 0 && Options.All(o => o == Later);
}

/// <summary>
/// The rules for paying an order in parts. The agent only says full or deposit (the customer's choice, when the business
/// offers both); every amount comes from the business's payment rules in the catalog, never from the agent.
/// </summary>
public static class Instalments
{
    /// <summary>How long a rest's checkout stays open after it's due (or after it's made, when that's later).</summary>
    public static readonly TimeSpan RestOpenFor = TimeSpan.FromDays(14);

    /// <summary>What the agent passed as payment: full, deposit, or nothing.</summary>
    public static PaymentInstalment? Parse(string? payment) => payment?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        LineTerms.Full => PaymentInstalment.Full,
        LineTerms.Deposit => PaymentInstalment.Deposit,
        _ => throw new CheckoutRefusedException("payment must be \"full\" or \"deposit\", as the customer chose from the options get_prices gave."),
    };

    /// <summary>
    /// How the cart is paid, from what the agent asked and what each item's rules allow. Refused, saying what to ask the
    /// customer, when the items can't be paid that way: a deposit nothing takes, in full what only takes a deposit, or no
    /// choice given when the customer has one to make. Items paid only on the day aren't paid through a cart at all.
    /// </summary>
    /// <param name="lines">Each line's label and its terms.</param>
    public static PaymentInstalment Choose(IReadOnlyList<(string Label, LineTerms Terms)> lines, PaymentInstalment? asked)
    {
        string[] onTheDay = lines.Where(l => l.Terms.OnlyLater).Select(l => l.Label).ToArray();
        if (onTheDay.Length > 0)
        {
            throw new CheckoutRefusedException($"{Join(onTheDay)} {(onTheDay.Length == 1 ? "is" : "are")} paid on the day, not through a checkout. "
                + "Book it and tell the customer they pay when they come; put anything else they're buying in a cart of its own.");
        }

        switch (asked)
        {
            case PaymentInstalment.Deposit:
                if (!lines.Any(l => l.Terms.Takes(LineTerms.Deposit)))
                {
                    throw new CheckoutRefusedException("None of these items takes a deposit: the business has them paid in full. "
                        + "Tell the customer, then call again with payment \"full\" (or leave payment out).");
                }

                return PaymentInstalment.Deposit;

            case PaymentInstalment.Full:
                string[] depositOnly = lines.Where(l => !l.Terms.Takes(LineTerms.Full)).Select(l => l.Label).ToArray();
                if (depositOnly.Length > 0)
                {
                    throw new CheckoutRefusedException($"{Join(depositOnly)} can only be paid with a deposit, as the business set it. "
                        + "Tell the customer, then call again with payment \"deposit\".");
                }

                return PaymentInstalment.Full;

            default:
                (string Label, LineTerms Terms)[] choices = lines.Where(l => l.Terms.Choice).ToArray();
                if (choices.Length > 0)
                {
                    string terms = string.Join(" ", choices.Where(c => c.Terms.Summary is not null).Select(c => $"{c.Label}: {c.Terms.Summary}."));
                    throw new CheckoutRefusedException($"The customer can pay for {Join(choices.Select(c => c.Label).ToArray())} in full or with a deposit. "
                        + (terms.Length > 0 ? terms + " " : "")
                        + "Ask them which they want, then call again with payment \"full\" or \"deposit\". Don't choose for them.");
                }

                return lines.Any(l => !l.Terms.Takes(LineTerms.Full)) ? PaymentInstalment.Deposit : PaymentInstalment.Full;
        }
    }

    /// <summary>
    /// The deposit for one of a line, when an order is paid by deposit and the line takes one; null when the line is
    /// paid in full. Never more than its price.
    /// </summary>
    public static long? DepositUnit(PaymentInstalment instalment, LineTerms terms, long unitMinor) =>
        instalment == PaymentInstalment.Deposit && terms.Takes(LineTerms.Deposit) && terms.DepositUnitMinor is { } deposit
            ? Math.Min(deposit, unitMinor)
            : null;

    /// <summary>
    /// Sets an order's amounts from its lines: what it charges now (TotalMinor), what the agent quoted for that
    /// (QuotedTotalMinor), and for a deposit the whole order's price and the days before the appointment the rest is due.
    /// </summary>
    public static void Total(PaymentOrder order, IReadOnlyList<PaymentOrderLine> lines, IReadOnlyList<LineTerms?>? terms = null)
    {
        order.TotalMinor = lines.Sum(l => l.PayNowMinor);
        order.QuotedTotalMinor = lines.Sum(l => l.QuotedPayNowMinor);
        bool deposit = order.Instalment == PaymentInstalment.Deposit;
        order.AgreedTotalMinor = deposit ? lines.Sum(l => l.LineTotalMinor) : null;
        if (terms is not null)
        {
            order.RestDaysBefore = deposit ? terms.Where(t => t is not null).Max(t => t!.RestDaysBefore) : null;
        }

        order.RestDueAt = deposit ? PaymentOrder.RestDue(order.AppointmentAt, order.RestDaysBefore) : null;
    }

    /// <summary>When the rest is due, in words: a date once the appointment is known, else how the business put it.</summary>
    public static string RestDueWords(PaymentOrder order) =>
        order.RestDueAt is { } due ? $"by {due:ddd d MMM}"
        : order.RestDaysBefore switch
        {
            null => "before it's sent or collected",
            0 => "on the day",
            1 => "1 day before",
            7 => "1 week before",
            int days => $"{days} days before",
        };

    /// <summary>
    /// The order for what's left after a paid deposit: the same items at the agreed prices, for the remaining amount.
    /// Never priced again and never holds stock: the deposit settled both. Open until two weeks after it's due.
    /// </summary>
    /// <param name="attempt">0 for the first rest; one more for each made again after the last ran out unpaid.</param>
    public static PaymentOrder RestFor(PaymentOrder deposit, DateTime now, int attempt = 0)
    {
        DateTime from = deposit.RestDueAt is { } due && due > now ? due : now;
        DateTime expires = from + RestOpenFor;
        long remaining = deposit.RemainingMinor;
        return new PaymentOrder
        {
            WorkspaceId = deposit.WorkspaceId,
            AgentId = deposit.AgentId,
            ConnectionId = deposit.ConnectionId,
            CustomerSender = deposit.CustomerSender,
            CustomerName = deposit.CustomerName,
            CustomerEmail = deposit.CustomerEmail,
            CustomerPhone = deposit.CustomerPhone,
            Note = deposit.Note,
            Reference = "prt_" + Guid.NewGuid().ToString("N"),
            IdempotencyKey = attempt == 0 ? $"rest:{deposit.Id:N}" : $"rest:{deposit.Id:N}:{attempt}",
            Status = PaymentOrderStatus.AwaitingCheckout,
            Currency = deposit.Currency,
            TotalMinor = remaining,
            QuotedTotalMinor = remaining,
            AgreedTotalMinor = deposit.AgreedTotalMinor,
            Instalment = PaymentInstalment.Rest,
            ParentOrderId = deposit.Id,
            RestDaysBefore = deposit.RestDaysBefore,
            AppointmentId = deposit.AppointmentId,
            AppointmentAt = deposit.AppointmentAt,
            RestDueAt = deposit.RestDueAt,
            Lines = [.. deposit.Lines.Select(l => l with { DepositUnitMinor = null, QuotedDepositUnitMinor = null, QuotedUnitPriceMinor = l.UnitPriceMinor })],
            HoldMode = CheckoutHoldMode.Never,
            Provider = deposit.Provider,
            CreatedAt = now,
            UpdatedAt = now,
            CheckoutExpiresAt = expires,
            ExpiresAt = expires,
        };
    }

    private static string Join(IReadOnlyList<string> labels) =>
        labels.Count == 1 ? labels[0] : string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1];
}
