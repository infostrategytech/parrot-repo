namespace Parrot.Web.Features.Dashboard.Catalog;

/// <summary>
/// What the Products list says about where the agent is with each item (designer, 23 November 2026): nothing
/// when it knows the item, and a plain word only when the owner has something to fix. Built on the AI team's
/// ingestion report the catalog already returns (item.ai); nothing here needs the backend.
/// </summary>
public static class AgentKnowledge
{
    /// <summary>How long a failure on the agent's side may retry by itself before the owner is told.</summary>
    public static readonly TimeSpan PatienceForFailures = TimeSpan.FromDays(1);

    public static int RejectedPhotos(CatalogEntry item) => item.AiPhotos.Count(photo => photo.Rejected);

    /// <summary>Why the photos weren't used, in the agent's words, or a plain fallback.</summary>
    public static string PhotoWhy(CatalogEntry item) =>
        string.Join(" ", item.AiPhotos.Where(photo => photo.Rejected).Select(photo => photo.Reason)
            .OfType<string>().Where(reason => reason.Length > 0).Distinct()
            .DefaultIfEmpty("It doesn't seem to show the item."));

    /// <summary>A failure on the agent's side that has gone on long enough to mention.</summary>
    public static bool StuckFailing(CatalogEntry item) =>
        item.Ai == AiProgress.Failed && item.AiReportedAt is { } at && DateTimeOffset.UtcNow - at > PatienceForFailures;

    /// <summary>An item the owner should look at: a photo or detail the agent couldn't use.</summary>
    public static bool NeedsLook(CatalogEntry item) => item.Ai == AiProgress.NeedsAttention;

    /// <summary>The line above the list when items need a look.</summary>
    public static string NeedsLookLine(IReadOnlyCollection<CatalogEntry> items)
    {
        int count = items.Count;
        bool photos = items.All(item => RejectedPhotos(item) > 0);
        bool details = items.All(item => RejectedPhotos(item) == 0);
        return (count, photos, details) switch
        {
            (1, true, _) => RejectedPhotos(items.First()) == 1
                ? "1 item has a photo your agent didn't use."
                : "1 item has photos your agent didn't use.",
            (_, true, _) => $"{count} items have photos your agent didn't use.",
            (1, _, true) => "1 item has details your agent couldn't use.",
            (_, _, true) => $"{count} items have details your agent couldn't use.",
            _ => $"{count} items have photos or details your agent couldn't use.",
        };
    }

    // ── The words (shared by the web and the phone, so both say the same) ─────────────────────────────────────

    /// <summary>
    /// The mark on a list row, or null for none. Knowing it is the normal case and shows nothing; catching up is a quiet
    /// grey line (Badge false); something the owner can fix is amber; the agent's own failure shows once it has lasted a
    /// day. Why is read out with the row's name.
    /// </summary>
    public static (string Label, Parrot.SharedComponents.DesignSystem.StatusTone Tone, bool Badge, string Why)? Mark(CatalogEntry item) => item.Ai switch
    {
        AiProgress.Updating => ("Updating your agent…", Parrot.SharedComponents.DesignSystem.StatusTone.Neutral, false, "Your change is saved. Your agent is learning it."),
        AiProgress.NeedsAttention when RejectedPhotos(item) is var rejected && rejected > 0 =>
            (rejected == 1 ? "Photo not used" : "Photos not used", Parrot.SharedComponents.DesignSystem.StatusTone.Warning, true, PhotoWhy(item)),
        AiProgress.NeedsAttention => ("Check details", Parrot.SharedComponents.DesignSystem.StatusTone.Warning, true, item.AiTextReason ?? "Your agent couldn't use this item's details."),
        AiProgress.Failed when StuckFailing(item) =>
            ("Agent couldn't check", Parrot.SharedComponents.DesignSystem.StatusTone.Neutral, true, "Your agent couldn't check part of this item, and is still trying."),
        _ => null,
    };

    /// <summary>The badge on the item's "What your agent knows" box.</summary>
    public static string BoxLabel(AiProgress state) => state switch
    {
        AiProgress.Updating => "Updating",
        AiProgress.Ready => "Up to date",
        AiProgress.NeedsAttention => "Needs a look",
        AiProgress.Failed => "Couldn't check all of it",
        _ => "Not in search",
    };

    public static Parrot.SharedComponents.DesignSystem.StatusTone BoxTone(AiProgress state) => state switch
    {
        AiProgress.Updating => Parrot.SharedComponents.DesignSystem.StatusTone.Info,
        AiProgress.Ready => Parrot.SharedComponents.DesignSystem.StatusTone.Success,
        AiProgress.NeedsAttention => Parrot.SharedComponents.DesignSystem.StatusTone.Warning,
        _ => Parrot.SharedComponents.DesignSystem.StatusTone.Neutral,
    };

    /// <summary>The box's one line on where the agent is with the item.</summary>
    public static string BoxSummary(CatalogEntry item, DateTimeOffset now) => item.Ai switch
    {
        AiProgress.Updating => "Your latest change is saved. Your agent is still learning it.",
        AiProgress.Ready => $"Your agent knows this item and can find it for customers.{Ago(item.AiReportedAt, now)}",
        AiProgress.NeedsAttention when RejectedPhotos(item) > 0 => RejectedPhotos(item) == 1
            ? "Your agent knows this item's details, but didn't use the photo marked below. Replace it with a clear photo of the item."
            : "Your agent knows this item's details, but didn't use the photos marked below. Replace them with clear photos of the item.",
        AiProgress.NeedsAttention => item.AiTextReason is { Length: > 0 } reason
            ? $"Your agent couldn't use this item's details: {reason}"
            : "Your agent couldn't use this item's details. Check them and save again.",
        AiProgress.Failed => "Your agent couldn't check part of this item. It tries again by itself. If a photo keeps failing, add it again.",
        _ => "This item is a draft or hidden, so your agent leaves it out.",
    };

    private static string Ago(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } when) return "";
        var age = now - when;
        var said = age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago"
            : when.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        return $" Updated {said}.";
    }

    public static string PhotoLabel(AiPhoto photo) => photo.Learned ? "Learned" : photo.Rejected ? "Not used" : "Couldn't check";

    public static Parrot.SharedComponents.DesignSystem.StatusTone PhotoTone(AiPhoto photo) =>
        photo.Learned ? Parrot.SharedComponents.DesignSystem.StatusTone.Success : photo.Rejected ? Parrot.SharedComponents.DesignSystem.StatusTone.Warning : Parrot.SharedComponents.DesignSystem.StatusTone.Neutral;

    public static string PhotoDetail(AiPhoto photo) => photo switch
    {
        { Learned: true, Caption: { Length: > 0 } caption } => $"Your agent sees: {caption}",
        { Learned: true } => "Your agent can find this item by this photo.",
        { Rejected: true } => photo.Reason ?? "It doesn't seem to show the item.",
        _ => photo.Reason is { Length: > 0 } reason ? $"{reason}. Your agent will try again." : "Your agent will try again.",
    };

    /// <summary>Takes the agent's latest report from a fresh read, leaving everything else on the page as it is.</summary>
    public static void TakeReport(CatalogEntry into, CatalogEntry from)
    {
        into.Ai = from.Ai;
        into.AiPhotos = [.. from.AiPhotos];
        into.AiTextReason = from.AiTextReason;
        into.AiReportedAt = from.AiReportedAt;
    }
}
