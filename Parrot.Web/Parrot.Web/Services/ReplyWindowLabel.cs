namespace Parrot.Web.Services;

/// <summary>The reply window's time left, as the inbox words it.</summary>
public static class ReplyWindowLabel
{
    public static string DescribeCountdown(DateTime endsAt, DateTime now)
    {
        var left = endsAt - now;
        if (left <= TimeSpan.Zero || left >= TimeSpan.FromHours(1)) return Describe(endsAt, now);

        var seconds = (int)Math.Ceiling(left.TotalSeconds);
        return seconds < 60
            ? $"{seconds}s left to reply"
            : $"{seconds / 60}m {seconds % 60:00}s left to reply";
    }

    // Round hours/minutes down, seconds up. Wake at the next label change or exactly at expiry.
    public static TimeSpan TimeUntilNextTick(DateTime endsAt, DateTime now)
    {
        var left = endsAt - now;
        if (left <= TimeSpan.Zero) return TimeSpan.Zero;
        if (left < TimeSpan.FromHours(1))
        {
            var ticks = left.Ticks % TimeSpan.TicksPerSecond;
            return ticks == 0 ? TimeSpan.FromSeconds(1) : TimeSpan.FromTicks(ticks);
        }
        return TimeSpan.FromTicks(left.Ticks % TimeSpan.TicksPerMinute + TimeSpan.TicksPerMillisecond);
    }

    public static string Describe(DateTime endsAt, DateTime now)
    {
        TimeSpan left = endsAt - now;
        if (left <= TimeSpan.Zero) return "Reply window closed";
        if (left < TimeSpan.FromMinutes(1)) return "Under 1m left to reply";
        if (left < TimeSpan.FromHours(1)) return $"{(int)left.TotalMinutes}m left to reply";
        return $"{(int)left.TotalHours}h {left.Minutes}m left to reply";
    }
}
