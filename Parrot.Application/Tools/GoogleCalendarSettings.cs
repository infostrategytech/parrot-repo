namespace Parrot.Application.Tools;

/// <summary>
/// Connecting Google Calendar. Off unless Tools:GoogleCalendar:Enabled is true. It uses login's Google client
/// (GoogleOAuth:ClientId and ClientSecret), and Google returns the person to the web app (FrontendSettings:BaseUrl),
/// which finishes the sign-in with their own session. Anything missing or wrong never stops the API: Google Calendar
/// simply can't be connected, the Tools page says "Coming soon", and the startup log says why (Missing).
/// </summary>
public sealed class GoogleCalendarSettings
{
    public const string SectionName = "Tools:GoogleCalendar";

    /// <summary>The page Google sends the browser back to, under the web app.</summary>
    public const string CallbackPath = "/dashboard/tools/google-calendar/callback";

    public bool Enabled { get; set; }

    /// <summary>Filled from FrontendSettings:BaseUrl: the web app's address, such as https://app.example.com.</summary>
    public string? WebBaseUrl { get; set; }

    /// <summary>Filled from GoogleOAuth:ClientId.</summary>
    public string? ClientId { get; set; }

    /// <summary>Filled from GoogleOAuth:ClientSecret.</summary>
    public string? ClientSecret { get; set; }

    public bool IsConfigured => Missing() is null;

    /// <summary>
    /// Why it can't be connected, in words for the startup log (no secrets), or null when it can. Off is a reason too.
    /// </summary>
    public string? Missing()
    {
        if (!Enabled)
        {
            return "Tools:GoogleCalendar:Enabled is not true";
        }

        if (string.IsNullOrWhiteSpace(ClientId) || LooksPlaceholder(ClientId))
        {
            return "GoogleOAuth:ClientId is not set to a real Google client";
        }

        if (string.IsNullOrWhiteSpace(ClientSecret) || LooksPlaceholder(ClientSecret))
        {
            return "GoogleOAuth:ClientSecret is not set";
        }

        return Problem();
    }

    public string RedirectUri => $"{WebBaseUrl!.TrimEnd('/')}{CallbackPath}";

    /// <summary>Null when the web address can take Google's answer; otherwise why.</summary>
    public string? Problem()
    {
        if (!Uri.TryCreate(WebBaseUrl, UriKind.Absolute, out Uri? uri) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IsLocal(uri))))
        {
            return "FrontendSettings:BaseUrl is not an https address with no query (http only on this machine)";
        }

        return null;
    }

    // The compose files and appsettings carry placeholders until a real client is set.
    private static bool LooksPlaceholder(string value) =>
        value.Contains("your-google", StringComparison.OrdinalIgnoreCase)
        || value.Contains("placeholder", StringComparison.OrdinalIgnoreCase)
        || value.Contains("not-configured", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocal(Uri uri) => uri.IsLoopback || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
