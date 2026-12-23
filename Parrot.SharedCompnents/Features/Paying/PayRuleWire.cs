using Parrot.Web.Features.Dashboard.Catalog;

namespace Parrot.Web.Features.Dashboard.Paying;

/// <summary>
/// A payment rule as the catalog service keeps it (PaymentRule: options, deposit, deposit_is_percent, rest_days_before,
/// free_cancel_hours), for the web and the phone alike. Serialized with the stores' snake_case options. options is the
/// set of ways the business accepts, which the customer picks from: full, deposit, both, or later on its own.
/// </summary>
public sealed record PayRuleBody(List<string> Options, decimal? Deposit = null, bool DepositIsPercent = true, int? RestDaysBefore = null, int? FreeCancelHours = null)
{
    /// <summary>The rule to send, or null when there's nothing complete to keep (the service refuses an unfinished one).</summary>
    public static PayRuleBody? From(PayRule? rule) => rule is { IsComplete: true, Upfront: { } upfront }
        ? new PayRuleBody(
            [.. rule.Accepted.Select(Name)],
            upfront == Paying.Upfront.Deposit ? rule.Deposit : null,
            rule.DepositIsPercent,
            upfront == Paying.Upfront.Deposit ? rule.RestDaysBefore : null,
            rule.Pays ? rule.FreeCancelHours : null)
        : null;

    /// <summary>An item's own rule, sent with its save. Only what pays by a rule carries one, so an item that has
    /// become ready-made (or was never a service) is saved without it rather than refused.</summary>
    public static PayRuleBody? For(CatalogEntry entry) => PayRule.AppliesTo(entry) ? From(entry.Payment) : null;

    public PayRule ToRule()
    {
        bool deposit = Options?.Contains("deposit") == true;
        return new()
        {
            Upfront = deposit ? Paying.Upfront.Deposit : Options?.Contains("later") == true ? Paying.Upfront.Later : Paying.Upfront.Full,
            AlsoFull = deposit && Options!.Contains("full"),
            Deposit = Deposit,
            DepositIsPercent = DepositIsPercent,
            RestDaysBefore = RestDaysBefore,
            FreeCancelHours = FreeCancelHours,
        };
    }

    private static string Name(Upfront upfront) => upfront switch
    {
        Paying.Upfront.Deposit => "deposit",
        Paying.Upfront.Later => "later",
        _ => "full",
    };

    // Compared by what it says, not by which list holds it.
    public bool Equals(PayRuleBody? other) => other is not null && (Options ?? []).SequenceEqual(other.Options ?? [])
        && Deposit == other.Deposit && DepositIsPercent == other.DepositIsPercent && RestDaysBefore == other.RestDaysBefore && FreeCancelHours == other.FreeCancelHours;

    public override int GetHashCode() => HashCode.Combine(string.Join(',', Options ?? []), Deposit, DepositIsPercent, RestDaysBefore, FreeCancelHours);
}

/// <summary>What GET and PUT /api/catalog/payment-rule answer: the default, null until it's set.</summary>
public sealed record PayDefaultBody(PayRuleBody? Rule);
