using System.Globalization;
using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Features.Dashboard.Catalog;

namespace Parrot.Web.Features.Dashboard.Paying;

/// <summary>What is paid to confirm. Later is paid on the day.</summary>
public enum Upfront { Full, Deposit, Later }


/// <summary>
/// What a customer pays to confirm a service or a made-to-order item, and until when cancelling is refunded (designer,
/// 17 December 2026, after comparing Fresha, Acuity, Booksy, Square, Calendly, Airbnb and Booking.com). One rule for
/// both: the payment says it, so the business isn't asked whether a service is booked or ordered. Kept to the fewest
/// choices (designer, 17 December 2026: the first versions confused people): three options; for a deposit, its amount
/// (a percentage or an amount in the workspace's currency) and when the rest is due; and a cancellation policy.
/// Nothing is chosen for the business: it sets each part itself. Ready-made and digital items are paid in full at checkout, as before.
/// Every payment goes to the business's yára wallet, so there's no choice of how. Kept by the catalog service (the
/// default on its catalog, an item's own on the item); see PayRuleBody for how it's sent.
/// </summary>
public sealed record PayRule
{
    /// <summary>Null until the business chooses (designer, 17 December 2026: nothing is set for them).</summary>
    public Upfront? Upfront { get; init; }

    /// <summary>With a deposit: customers may pay the whole price instead, and choose which (team, 22 December 2026: the
    /// business decides what it accepts, the customer picks from that). Pay later is only ever offered on its own, as
    /// customers would all take it.</summary>
    public bool AlsoFull { get; init; }

    /// <summary>The ways customers may pay, as the catalog keeps them: full, deposit, both, or later.</summary>
    public IReadOnlyList<Upfront> Accepted => Upfront switch
    {
        null => [],
        Paying.Upfront.Deposit when AlsoFull => [Paying.Upfront.Full, Paying.Upfront.Deposit],
        { } one => [one],
    };

    /// <summary>A deposit as a percentage of the price agreed with the customer (true) or an amount (false).</summary>
    public bool DepositIsPercent { get; init; } = true;

    /// <summary>The deposit; null until typed.</summary>
    public decimal? Deposit { get; init; }

    /// <summary>Days before the day the rest of a deposit is due; 0 is on the day, null until chosen. Any number the
    /// business sets (designer, 17 December 2026: not locked to a few choices).</summary>
    public int? RestDaysBefore { get; init; }

    /// <summary>The cancellation policy: hours before the day a cancelled booking is still refunded, <see
    /// cref="NoRefunds"/> for none, null until chosen. Only asked when something is paid upfront. A set number of days is
    /// kept as hours (30 days is 720). The business gives every refund itself: agents only say the policy and pass
    /// refund requests on (designer, 17 December 2026).</summary>
    public int? FreeCancelHours { get; init; }

    public const int NoRefunds = 0;

    public bool Pays => Upfront is Paying.Upfront.Full or Paying.Upfront.Deposit;

    /// <summary>Nothing chosen yet.</summary>
    public bool IsEmpty => Upfront is null;

    /// <summary>Everything its choice asks is filled in.</summary>
    public bool IsComplete => Upfront is not null
        && (Upfront != Paying.Upfront.Deposit || Deposit is not null && RestDaysBefore is not null)
        && (!Pays || FreeCancelHours is not null);

    /// <summary>Where a business starts: nothing chosen.</summary>
    public static PayRule Start { get; } = new();

/// <summary>Items paid this way: services, and products or food made to order.</summary>
    public static bool AppliesTo(CatalogKind kind, bool madeToOrder) =>
        kind == CatalogKind.Service || kind is CatalogKind.Product or CatalogKind.Food && madeToOrder;

    public static bool AppliesTo(CatalogEntry entry) => AppliesTo(entry.Kind, entry.MadeToOrder);
}

/// <summary>The fixed choices and the words for them, shared by the web and the phone.</summary>
public static class PayWords
{
    public static IReadOnlyList<int> RestDays { get; } = [0, 1, 3, 7];
    public const int MaxDays = 365;
    public static IReadOnlyList<int> CancelHours { get; } = [24, 72, 168, PayRule.NoRefunds];

    public static string Upfront(Upfront upfront) => upfront switch
    {
        Paying.Upfront.Deposit => "Deposit",
        Paying.Upfront.Later => "Pay later",
        _ => "Pay in full",
    };

    /// <summary>What the option means, in a few words (designer, 17 December 2026).</summary>
    public static string UpfrontLine(Upfront upfront) => upfront switch
    {
        Paying.Upfront.Deposit => "Customers pay part to confirm, and the rest later.",
        Paying.Upfront.Later => "Customers pay on the day.",
        _ => "Customers pay the whole price to confirm.",
    };

    public static string Rest(int days) => days switch
    {
        0 => "On the day",
        1 => "1 day before",
        7 => "1 week before",
        _ => $"{days} days before",
    };

    /// <summary>A cancellation policy, as its choice reads: "Free up to 24 hours before", "No refunds".</summary>
    public static string Cancel(int hours) => hours == PayRule.NoRefunds ? "No refunds" : $"Free {Window(hours)}";

    private static string Window(int hours) => hours switch
    {
        24 => "up to 24 hours before",
        168 => "up to 1 week before",
        _ when hours % 24 == 0 => $"up to {hours / 24} days before",
        _ => $"up to {hours} hours before",
    };

    /// <summary>The rule in one line, for an item that follows the default: "50% deposit, rest on the day · free
    /// cancellation up to 24 hours before". Empty while nothing is chosen.</summary>
    public static string Summary(PayRule rule, string? currency = null, bool madeToOrder = false)
    {
        var paying = rule.Upfront switch
        {
            null => "",
            Paying.Upfront.Deposit => rule.AlsoFull
                ? $"Pay in full, or a {DepositText(rule, currency)} deposit with the rest {RestWhen(rule, madeToOrder)}"
                : $"{DepositText(rule, currency)} deposit, rest {RestWhen(rule, madeToOrder)}",
            Paying.Upfront.Later => "Pay later",
            _ => "Pay in full",
        };
        if (!rule.Pays || rule.FreeCancelHours is not { } hours) return paying;
        return $"{paying} · {(hours == PayRule.NoRefunds ? "no refunds" : $"free cancellation {Window(hours)}")}";
    }

    private static string RestWhen(PayRule rule, bool madeToOrder) =>
        madeToOrder ? "before it's sent or collected" : rule.RestDaysBefore is { } days ? Rest(days).ToLowerInvariant() : "later";

    public static string DepositText(PayRule rule, string? currency = null) => rule.Deposit is not { } deposit ? ""
        : rule.DepositIsPercent ? $"{deposit.ToString("0.##", CultureInfo.InvariantCulture)}%" : CurrencyAmount.Format(deposit, currency);

    /// <summary>The amount a percentage deposit comes to on a price, or null without a set price.</summary>
    public static decimal? DepositOn(PayRule rule, decimal? price) => rule.DepositIsPercent && price is { } value && rule.Deposit is { } deposit
        ? Math.Round(value * deposit / 100m, 0, MidpointRounding.AwayFromZero) : null;
}

/// <summary>Where the business's default payment rule is kept: the catalog service (ApiPayRules), or the session
/// (SessionPayRules) when no catalog is set up.</summary>
public interface IPayRulesStore
{
    /// <summary>The default, or null until it's set (with the first service or made-to-order item, or in Settings).</summary>
    Task<PayRule?> ReadAsync(CancellationToken cancellationToken = default);
    Task<PayRule> SaveAsync(PayRule rule, CancellationToken cancellationToken = default);
}

/// <summary>The session's default payment rule, for when no catalog service is set up.</summary>
public sealed class SessionPayRules : IPayRulesStore
{
    // Not set at first: the business sets it with its first service or in Settings.
    private PayRule? _rule;
    public Task<PayRule?> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_rule);
    public Task<PayRule> SaveAsync(PayRule rule, CancellationToken cancellationToken = default) => Task.FromResult((_rule = rule)!);
}
