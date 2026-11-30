namespace Parrot.Application.Tools;

/// <summary>
/// Connecting Google Calendar. Off unless Tools:GoogleCalendar:Enabled is true. It uses login's Google client
/// (GoogleOAuth:ClientId and ClientSecret), and Google returns the person to the web app (FrontendSettings:BaseUrl),
/// which finishes the sign-in with their own session. Off, or without a real Google client, Google Calendar can't be
/// connected and the Tools page says "Coming soon"; the API still starts.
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

    public bool IsConfigured =>
        Enabled
        && !string.IsNullOrWhiteSpace(WebBaseUrl)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(ClientId)
        // The compose files and appsettings carry placeholders until a real client is set.
        && !ClientId.Contains("your-google", StringComparison.OrdinalIgnoreCase)
        && !ClientId.Contains("placeholder", StringComparison.OrdinalIgnoreCase)
        && !ClientId.Contains("not-configured", StringComparison.OrdinalIgnoreCase);

    public string RedirectUri => $"{WebBaseUrl!.TrimEnd('/')}{CallbackPath}";

    /// <summary>Null when valid; otherwise why, for startup to fail on. Only checked when it's turned on.</summary>
    public string? Problem()
    {
        if (!Enabled)
        {
            return null;
        }

        if (!Uri.TryCreate(WebBaseUrl, UriKind.Absolute, out Uri? uri) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IsLocal(uri))))
        {
            return "Tools:GoogleCalendar:Enabled needs FrontendSettings:BaseUrl to be an https address with no query (http only on this machine).";
        }

        return null;
    }

    private static bool IsLocal(Uri uri) => uri.IsLoopback || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
