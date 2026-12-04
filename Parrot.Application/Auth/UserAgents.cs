namespace Parrot.Application.Auth;

/// <summary>
/// A browser's User-Agent as a person would name the device: "Chrome on macOS", "Safari on iPhone". Only for the list
/// of signed-in devices; nothing is decided by it, and a User-Agent can say anything.
/// </summary>
public static class UserAgents
{
    /// <summary>The browser and system it names, "Browser on System"; null when it isn't a browser's.</summary>
    public static string? Describe(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent) || !userAgent.Contains("Mozilla/", StringComparison.Ordinal))
        {
            return null;
        }

        string? browser = Browser(userAgent);
        string? system = System(userAgent);
        return (browser, system) switch
        {
            ({ } b, { } s) => $"{b} on {s}",
            ({ } b, null) => b,
            (null, { } s) => $"Browser on {s}",
            _ => null,
        };
    }

    /// <summary>Whether a User-Agent is a web browser's (as against an app or a script).</summary>
    public static bool IsBrowser(string? userAgent) => Describe(userAgent) is not null;

    // Order matters: Edge and Opera say Chrome too, and Chrome says Safari.
    private static string? Browser(string ua) =>
        Has(ua, "Edg/") || Has(ua, "EdgA/") || Has(ua, "EdgiOS/") ? "Edge"
        : Has(ua, "OPR/") || Has(ua, "Opera") ? "Opera"
        : Has(ua, "SamsungBrowser/") ? "Samsung Internet"
        : Has(ua, "Firefox/") || Has(ua, "FxiOS/") ? "Firefox"
        : Has(ua, "CriOS/") || Has(ua, "Chrome/") ? "Chrome"
        : Has(ua, "Safari/") ? "Safari"
        : null;

    private static string? System(string ua) =>
        Has(ua, "iPhone") ? "iPhone"
        : Has(ua, "iPad") ? "iPad"
        : Has(ua, "Android") ? "Android"
        : Has(ua, "Windows") ? "Windows"
        : Has(ua, "CrOS") ? "ChromeOS"
        : Has(ua, "Mac OS X") || Has(ua, "Macintosh") ? "macOS"
        : Has(ua, "Linux") ? "Linux"
        : null;

    private static bool Has(string ua, string part) => ua.Contains(part, StringComparison.Ordinal);
}
