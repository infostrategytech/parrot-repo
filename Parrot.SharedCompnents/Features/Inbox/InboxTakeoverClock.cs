using System.Globalization;

namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>Presentation only. An elapsed local clock never grants reply ownership.</summary>
public static class InboxTakeoverClock
{
    public static readonly TimeSpan CountdownWindow = TimeSpan.FromMinutes(15);
    public static bool IsCountingDown(DateTimeOffset until, DateTimeOffset now) => until > now && until - now <= CountdownWindow;
    public static string Remaining(DateTimeOffset until, DateTimeOffset now)
    {
        var seconds = Math.Max(0, (int)Math.Ceiling((until - now).TotalSeconds));
        return $"{seconds / 60:00}:{seconds % 60:00}";
    }
    public static string Label(DateTimeOffset until, DateTimeOffset now, string agentName, bool several = false) =>
        until <= now ? "Checking reply control…" : IsCountingDown(until, now)
            ? $"{Remaining(until, now)} until {agentName} {(several ? "resume" : "resumes")}"
            : $"Until {until.ToLocalTime().ToString("h:mm tt", CultureInfo.CurrentCulture)}";
    public static TimeSpan NextTick(DateTimeOffset until, DateTimeOffset now) =>
        until - now > CountdownWindow ? TimeSpan.FromSeconds(Math.Clamp((until - now - CountdownWindow).TotalSeconds, 0.1, 30)) : TimeSpan.FromSeconds(1);
}
