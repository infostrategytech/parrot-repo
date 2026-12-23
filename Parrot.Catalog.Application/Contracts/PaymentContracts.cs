using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parrot.Domain.Exceptions;

namespace Parrot.Catalog.Application.Contracts;

// ---- payment rules: how a customer pays for a service or a made-to-order item ----
//
// The designer's rule (17 December 2026): one of three options, a deposit's amount and when the rest is due, and a
// cancellation policy. The workspace has a default; a service or a made-to-order product or food may have its own,
// which replaces the default whole. Ready-made and digital items are always paid in full. Refunds are the business's:
// the agent only says the policy and passes refund requests on.

[Description("A way to pay. full: the whole price to confirm. deposit: part now, the rest later. later: nothing now; paid on the day.")]
public enum PaymentUpfront
{
    Full,
    Deposit,
    Later,
}

[Description("How a customer may pay for a service or a made-to-order item: the business accepts one or more ways and the customer picks one. "
    + "options: full, deposit, or both; or later on its own (customers offered pay later would all take it). "
    + "deposit and rest_days_before are needed when deposit is accepted: deposit is a percentage of the price (deposit_is_percent true, above 0 and below 100) "
    + "or an amount in the catalog's currency; rest_days_before is how many days before the appointment the rest is due (0: on the day). "
    + "free_cancel_hours is needed when anything is paid upfront: hours before the appointment a cancellation is still refunded, 0 for no refunds.")]
public sealed record PaymentRule(
    IReadOnlyList<PaymentUpfront> Options,
    decimal? Deposit = null,
    bool DepositIsPercent = true,
    int? RestDaysBefore = null,
    int? FreeCancelHours = null)
{
    public const int NoRefunds = 0;
    public const int MaxDaysBefore = 365;
    public const int MaxCancelHours = MaxDaysBefore * 24;

    /// <summary>Paid in full at checkout: what every item no rule applies to is.</summary>
    public static PaymentRule Full { get; } = new([PaymentUpfront.Full]);

    public bool Accepts(PaymentUpfront option) => Options?.Contains(option) == true;

    /// <summary>Something is paid to confirm, whichever way the customer picks.</summary>
    [JsonIgnore]
    public bool Pays => Accepts(PaymentUpfront.Full) || Accepts(PaymentUpfront.Deposit);

    /// <summary>
    /// The rule as it is kept: refused when what it accepts isn't filled in, with its options in one order and what
    /// they don't use dropped, so a rule switched from a deposit to pay later doesn't keep a stale deposit.
    /// </summary>
    public static PaymentRule Validate(PaymentRule? rule, string field = "payment")
    {
        if (rule?.Options is not { Count: > 0 } given)
        {
            throw new ValidationException($"{field}.options needs at least one of full, deposit or later.");
        }

        if (given.Any(o => !Enum.IsDefined(o)))
        {
            throw new ValidationException($"{field}.options may hold only full, deposit and later.");
        }

        PaymentUpfront[] options = [.. given.Distinct().Order()];
        if (options.Contains(PaymentUpfront.Later) && options.Length > 1)
        {
            throw new ValidationException($"{field}.options: pay later can't be offered with other options, as customers would all choose it.");
        }

        decimal? deposit = null;
        int? restDays = null;
        bool percent = true;
        if (options.Contains(PaymentUpfront.Deposit))
        {
            percent = rule.DepositIsPercent;
            deposit = rule.Deposit ?? throw new ValidationException($"{field}.deposit is required when a deposit is accepted.");
            if (deposit <= 0)
            {
                throw new ValidationException($"{field}.deposit must be more than 0.");
            }

            if (percent && deposit >= 100)
            {
                throw new ValidationException($"{field}.deposit must be below 100%; accept payment in full instead.");
            }

            if (decimal.Round(deposit.Value, 2) != deposit.Value)
            {
                throw new ValidationException($"{field}.deposit can have at most 2 decimal places.");
            }

            restDays = rule.RestDaysBefore ?? throw new ValidationException($"{field}.rest_days_before is required when a deposit is accepted.");
            if (restDays is < 0 or > MaxDaysBefore)
            {
                throw new ValidationException($"{field}.rest_days_before must be between 0 and {MaxDaysBefore}.");
            }
        }

        int? cancel = null;
        if (!options.Contains(PaymentUpfront.Later))
        {
            cancel = rule.FreeCancelHours ?? throw new ValidationException($"{field}.free_cancel_hours is required when something is paid upfront (0 for no refunds).");
            if (cancel is < 0 or > MaxCancelHours)
            {
                throw new ValidationException($"{field}.free_cancel_hours must be between 0 and {MaxCancelHours}.");
            }
        }

        return new PaymentRule(options, deposit, percent, restDays, cancel);
    }

    // Two rules are the same when they accept the same ways and set the same terms (a list is otherwise compared by reference).
    public bool Equals(PaymentRule? other) => other is not null
        && (Options ?? []).SequenceEqual(other.Options ?? [])
        && Deposit == other.Deposit && DepositIsPercent == other.DepositIsPercent
        && RestDaysBefore == other.RestDaysBefore && FreeCancelHours == other.FreeCancelHours;

    public override int GetHashCode() => HashCode.Combine(string.Join(',', Options ?? []), Deposit, DepositIsPercent, RestDaysBefore, FreeCancelHours);

    // Kept in jsonb in the same snake_case the API speaks, so a column reads like the API's own answer.
    private static readonly JsonSerializerOptions Stored = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Stored);

    /// <summary>A stored rule, or null for none (or one that no longer reads: the item then follows the default).</summary>
    public static PaymentRule? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PaymentRule>(json, Stored) is { Options.Count: > 0 } rule ? rule : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[Description("The workspace's default payment rule, which services and made-to-order items follow unless they have their own. rule is null until the business sets it.")]
public sealed record PaymentDefaultResponse(PaymentRule? Rule);

/// <summary>Which rule an item is paid by, and the words for it, shared by the catalog's events and the agent's tools.</summary>
public static class PaymentTerms
{
    /// <summary>Items paid by a rule: services, and products or food made to order. The rest are paid in full.</summary>
    public static bool AppliesTo(bool isService, bool madeToOrder) => isService || madeToOrder;

    /// <summary>The rule an item is paid by: its own, else the default; pay in full when no rule applies or none is set.</summary>
    public static (PaymentRule Rule, string Source) Effective(bool applies, PaymentRule? own, PaymentRule? workspaceDefault)
        => !applies ? (PaymentRule.Full, "always_full")
            : own is not null ? (own, "own")
            : workspaceDefault is not null ? (workspaceDefault, "default")
            : (PaymentRule.Full, "not_set");

    /// <summary>What checkout takes to confirm when the customer pays this way at a price: the price, the deposit (never
    /// more than the price), or nothing. Null when that depends on a price there isn't (on request, or not set).</summary>
    public static decimal? PayNow(PaymentRule rule, PaymentUpfront option, decimal? price) => option switch
    {
        PaymentUpfront.Later => 0m,
        PaymentUpfront.Deposit => DepositOn(rule, price),
        _ => price,
    };

    /// <summary>The deposit at a price, or null when no deposit is accepted or it's a percentage of a price there isn't.</summary>
    public static decimal? DepositOn(PaymentRule rule, decimal? price)
        => !rule.Accepts(PaymentUpfront.Deposit) || rule.Deposit is not { } deposit ? null
            : !rule.DepositIsPercent ? (price is { } p ? Math.Min(deposit, p) : deposit)
            : price is { } q ? Math.Round(q * deposit / 100m, 0, MidpointRounding.AwayFromZero)
            : null;

    /// <summary>When the rest of a deposit is due, in words: "on the day", "3 days before", "before it's sent or collected".</summary>
    public static string? RestDue(PaymentRule rule, bool isService)
        => !rule.Accepts(PaymentUpfront.Deposit) ? null
            : !isService ? "before it's sent or collected"
            : rule.RestDaysBefore switch
            {
                null => null,
                0 => "on the day",
                1 => "1 day before",
                7 => "1 week before",
                { } days => $"{days} days before",
            };

    /// <summary>The cancellation policy in words, or null when nothing is paid upfront.</summary>
    public static string? Cancellation(PaymentRule rule)
        => !rule.Pays || rule.FreeCancelHours is not { } hours ? null
            : hours == PaymentRule.NoRefunds ? "No refunds once paid."
            : $"Free cancellation up to {Window(hours)} before; no refund after that.";

    private static string Window(int hours) => hours switch
    {
        24 => "24 hours",
        168 => "1 week",
        _ when hours % 24 == 0 => $"{hours / 24} days",
        1 => "1 hour",
        _ => $"{hours} hours",
    };

    /// <summary>The rule in one line, as the dashboard writes it: "Pay in full, or a 30% deposit with the rest 1 day
    /// before · free cancellation up to 24 hours before".</summary>
    public static string Summary(PaymentRule rule, bool isService, string? currency)
    {
        string deposit = $"{DepositText(rule, currency)} deposit";
        string rest = RestDue(rule, isService) ?? "later";
        string paying = (rule.Accepts(PaymentUpfront.Full), rule.Accepts(PaymentUpfront.Deposit)) switch
        {
            (true, true) => $"Pay in full, or a {deposit} with the rest {rest}",
            (false, true) => $"{deposit}, rest {rest}",
            (true, false) => "Pay in full",
            _ => "Pay later, on the day",
        };
        paying = char.ToUpperInvariant(paying[0]) + paying[1..];
        return !rule.Pays || rule.FreeCancelHours is not { } hours ? paying
            : $"{paying} · {(hours == PaymentRule.NoRefunds ? "no refunds" : $"free cancellation up to {Window(hours)} before")}";
    }

    private static string DepositText(PaymentRule rule, string? currency) => rule.Deposit is not { } deposit ? ""
        : rule.DepositIsPercent ? $"{deposit.ToString("0.##", CultureInfo.InvariantCulture)}%"
        : $"{currency ?? ""} {deposit.ToString("#,0.##", CultureInfo.InvariantCulture)}".Trim();
}
