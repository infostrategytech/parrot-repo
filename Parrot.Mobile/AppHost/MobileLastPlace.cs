using System.Globalization;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Where the person was when they left yára (designer, 25 November 2026: "I was on Inbox, minimised, came back to
/// Overview"). Android may close an app in the background to free memory; coming back soon after, yára reopens where
/// they were, as phone apps do. After a long break, or after signing out, it starts at Overview.
/// </summary>
public sealed class MobileLastPlace(IMobileDeviceMemory memory, TimeProvider? clock = null)
{
    private const string RouteKey = "yara.last.route", AtKey = "yara.last.at";
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(30);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The page showing now, and when: called as pages change and when the app leaves the screen.</summary>
    public void Keep(string route)
    {
        if (!IsWorkspaceRoute(route)) return;
        memory.Set(RouteKey, route);
        memory.Set(AtKey, _clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The page to reopen, once, if they left it recently.</summary>
    public string? TakeRecent()
    {
        var route = memory.Get(RouteKey);
        var at = long.TryParse(memory.Get(AtKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : (DateTimeOffset?)null;
        Forget();
        return route is { Length: > 0 } && IsWorkspaceRoute(route) && at is { } left && _clock.GetUtcNow() - left < Recent ? route : null;
    }

    public void Forget() { memory.Set(RouteKey, null); memory.Set(AtKey, null); }
    // Sign-out and two-factor navigation may be observed while the old layout
    // disposes. Neither an auth screen nor its query string is a place to resume.
    private static bool IsWorkspaceRoute(string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return false;
        var path = route.Split('?', '#')[0];
        if (path == MobileRoutes.AddWorkspace) return false;
        return path == MobileRoutes.Overview || path.StartsWith(MobileRoutes.Overview + "/", StringComparison.Ordinal);
    }
}
