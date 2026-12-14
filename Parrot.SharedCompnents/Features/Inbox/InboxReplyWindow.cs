namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>The channel's reply window. The phone says what to do and by when ("Reply within 39 min", designer,
/// 16 November 2026): "39m left to reply on WhatsApp" was short but unclear.</summary>
public static class InboxReplyWindow
{
    /// <summary>When the phone starts showing the time left (designer, 16 November 2026): two hours.</summary>
    public static readonly TimeSpan Warning = TimeSpan.FromHours(2);
    public static bool IsClosing(DateTimeOffset endsAt, DateTimeOffset now) => endsAt > now && endsAt - now < Warning;
    /// <summary>"1 hr 11 min", "39 min", "a minute": how long the channel still takes replies.</summary>
    public static string Left(DateTimeOffset endsAt, DateTimeOffset now)
    {
        var left = endsAt - now;
        if (left < TimeSpan.FromMinutes(1)) return "a minute";
        if (left < TimeSpan.FromHours(1)) return $"{(int)left.TotalMinutes} min";
        return left.Minutes == 0 ? $"{(int)left.TotalHours} hr" : $"{(int)left.TotalHours} hr {left.Minutes} min";
    }

    /// <summary>"1h 12m 05s", "38m 09s", "42s": the phone's line above the reply box counts down by the second while it
    /// shows (designer, 13 December 2026), so people can see the time going.</summary>
    public static string Countdown(DateTimeOffset endsAt, DateTimeOffset now)
    {
        var left = endsAt - now;
        if (left <= TimeSpan.Zero) return "0s";
        if (left < TimeSpan.FromMinutes(1)) return $"{left.Seconds}s";
        if (left < TimeSpan.FromHours(1)) return $"{left.Minutes}m {left.Seconds:00}s";
        return $"{(int)left.TotalHours}h {left.Minutes:00}m {left.Seconds:00}s";
    }

    public static string Describe(DateTimeOffset endsAt, DateTimeOffset now)
    {
        var left = endsAt - now;
        if (left <= TimeSpan.Zero) return "Reply window closed";
        if (left < TimeSpan.FromMinutes(1)) return "Reply within a minute";
        if (left < TimeSpan.FromHours(1)) return $"Reply within {(int)left.TotalMinutes} min";
        return left.Minutes == 0 ? $"Reply within {(int)left.TotalHours} hr" : $"Reply within {(int)left.TotalHours} hr {left.Minutes} min";
    }
}
