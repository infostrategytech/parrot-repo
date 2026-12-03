namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>The channel's reply window. The phone says what to do and by when ("Reply within 39 min", designer,
/// 16 November 2026): "39m left to reply on WhatsApp" was short but unclear.</summary>
public static class InboxReplyWindow
{
    /// <summary>When the phone starts showing the time left (designer, 16 November 2026): two hours.</summary>
    public static readonly TimeSpan Warning = TimeSpan.FromHours(2);
    public static bool IsClosing(DateTimeOffset endsAt, DateTimeOffset now) => endsAt > now && endsAt - now < Warning;
    public static string Describe(DateTimeOffset endsAt, DateTimeOffset now)
    {
        var left = endsAt - now;
        if (left <= TimeSpan.Zero) return "Reply window closed";
        if (left < TimeSpan.FromMinutes(1)) return "Reply within a minute";
        if (left < TimeSpan.FromHours(1)) return $"Reply within {(int)left.TotalMinutes} min";
        return left.Minutes == 0 ? $"Reply within {(int)left.TotalHours} hr" : $"Reply within {(int)left.TotalHours} hr {left.Minutes} min";
    }
}
