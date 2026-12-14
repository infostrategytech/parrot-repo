using System.Globalization;

namespace Parrot.Mobile.AppHost;

/// <summary>The workspace's wallet (GET api/payments/wallet): what it holds now, everything in and out, and when it last moved.</summary>
public sealed record MobileWalletBalance(decimal Balance, string Currency, decimal TotalIn, decimal TotalOut, DateTime? UpdatedAt);

/// <summary>
/// One movement, as the web's WalletEntry: Type "Credit" (money in) or "Debit" (money out); Status "Success" or "Failed"
/// (on record, the balance didn't move); Kind "Payment", "Fee", "Payout" or "Adjustment"; ByName who made it happen.
/// </summary>
public sealed record MobileWalletEntry(Guid Id, string Type, string Status, string Kind, decimal Amount, decimal BalanceAfter,
    string Currency, string Description, string Reference, Guid? OrderId, string? ProviderTransactionId, string ActionBy,
    string ByName, DateTime CreatedAt)
{
    public bool IsCredit => string.Equals(Type, "Credit", StringComparison.OrdinalIgnoreCase);
    public bool Failed => string.Equals(Status, "Failed", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A page of movements, newest first.</summary>
public sealed record MobileWalletEntries(IReadOnlyList<MobileWalletEntry> Items, int Page, int PageSize, int Total);

/// <summary>
/// A checkout link from the last 30 days that hasn't been recorded paid (GET api/payments/orders/unconfirmed). State is
/// "waiting" (still open), "expired" or "replaced"; only waiting ones mean anything to the owner.
/// </summary>
public sealed record MobileWalletLink(Guid OrderId, string? CustomerName, string Items, decimal Total, string Currency, string State,
    string Reference, DateTime CreatedAt, DateTime? PaymentStartedAt)
{
    public bool Waiting => string.Equals(State, "waiting", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What asking the payment provider found: Paid once it's recorded, and the sentence to show.</summary>
public sealed record MobileWalletCheck(bool Paid, string Message);

/// <summary>Only the business owner may see the wallet (the API answers 403).</summary>
public sealed class MobileWalletForbiddenException() : Exception("Only the business owner can see the wallet.");

/// <summary>A refusal the API words for people (its error envelope's message), such as a check that couldn't run.</summary>
public sealed class MobileWalletRefusedException(string message) : Exception(message);

/// <summary>
/// The wallet on the phone (designer, 9 December 2026: "bring wallet from the web into the app"): the web's reads, and
/// "Check payment" on a link a customer says they paid. Withdrawals don't exist yet, on the web either.
/// </summary>
public interface IMobileWallet
{
    bool Available { get; }
    Task<MobileWalletBalance> ReadAsync(CancellationToken token);
    /// <summary>A page of movements; type "Credit" or "Debit", status "Success" or "Failed"; null for all. Up to 100 a page.</summary>
    Task<MobileWalletEntries> EntriesAsync(int page, int pageSize, string? type, string? status, CancellationToken token);
    Task<IReadOnlyList<MobileWalletLink>> LinksAsync(CancellationToken token);
    Task<MobileWalletCheck> CheckAsync(Guid orderId, CancellationToken token);
}

public sealed class UnavailableMobileWallet : IMobileWallet
{
    public bool Available => false;
    public Task<MobileWalletBalance> ReadAsync(CancellationToken token) => throw new InvalidOperationException("The wallet isn't connected.");
    public Task<MobileWalletEntries> EntriesAsync(int page, int pageSize, string? type, string? status, CancellationToken token) => throw new InvalidOperationException("The wallet isn't connected.");
    public Task<IReadOnlyList<MobileWalletLink>> LinksAsync(CancellationToken token) => throw new InvalidOperationException("The wallet isn't connected.");
    public Task<MobileWalletCheck> CheckAsync(Guid orderId, CancellationToken token) => throw new InvalidOperationException("The wallet isn't connected.");
}

/// <summary>How the wallet words money and movements, as the web's WalletText.</summary>
public static class MobileWalletWords
{
    public static string Money(decimal amount, string? currency) => Parrot.SharedComponents.DesignSystem.CurrencyAmount.Format(amount, string.IsNullOrWhiteSpace(currency) ? "NGN" : currency);

    public static string Kind(string? kind) => kind switch
    {
        "Payment" => "Customer payment",
        "Fee" => "Fee",
        "Payout" => "Payout",
        "Adjustment" => "Adjustment",
        _ => kind ?? "",
    };

    /// <summary>
    /// Who paid, and for what, from the movement's description: the API writes "Payment from Shalom Ogbeche for 1 x A cup"
    /// ("Payment from . for …" when it has no name); the web's demo "Amaka Obi: 3 × cushion cover".
    /// </summary>
    public static (string Who, string What) Split(string description)
    {
        var from = System.Text.RegularExpressions.Regex.Match(description, @"^Payment from (?<who>.*?) for (?<what>.+)$", System.Text.RegularExpressions.RegexOptions.Singleline);
        if (from.Success) return (Named(from.Groups["who"].Value), from.Groups["what"].Value.Trim());
        var at = description.IndexOf(": ", StringComparison.Ordinal);
        return at > 0 ? (Named(description[..at]), description[(at + 2)..]) : (description, "Customer payment");
    }

    private static string Named(string who) => who.Trim().Trim('.').Trim() is { Length: > 0 } name ? name : "A customer";

    public static DateTime Local(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
    public static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(Local(utc));

    public static string DayName(DateOnly day, DateOnly today) =>
        day == today ? "Today" : day == today.AddDays(-1) ? "Yesterday" : day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    public static string Time(DateTime utc) => Local(utc).ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();

    public static string When(DateTime utc) => Local(utc).ToString("d MMM yyyy, h:mm tt", CultureInfo.InvariantCulture).Replace("AM", "am").Replace("PM", "pm");

    /// <summary>"Just now", "38 min ago", "2 h ago", "Yesterday", "28 Nov".</summary>
    public static string Ago(DateTime utc, DateTime now)
    {
        var age = now.ToUniversalTime() - DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        if (age.TotalMinutes < 1) return "Just now";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes} min ago";
        var day = Day(utc);
        var today = DateOnly.FromDateTime(now);
        if (day == today) return $"{(int)age.TotalHours} h ago";
        if (day == today.AddDays(-1)) return "Yesterday";
        return Local(utc).ToString("d MMM", CultureInfo.InvariantCulture);
    }
}
