namespace Parrot.Application.Tools;

/// <summary>
/// Connecting Google Calendar. It uses login's Google client (GoogleOAuth:ClientId and ClientSecret), so the only
/// setting of its own is where Google sends people back: Tools:GoogleCalendar:CallbackBaseUrl, the API's public
/// address. Without it, or without a real Google client, Google Calendar can't be connected and the Tools page
/// says "Coming soon"; the API still starts.
/// </summary>
public sealed class GoogleCalendarSettings
{
    public const string SectionName = "Tools:GoogleCalendar";

    /// <summary>The API's public address, such as https://api.example.com. http only for localhost.</summary>
    public string? CallbackBaseUrl { get; set; }

    /// <summary>Filled from GoogleOAuth:ClientId.</summary>
    public string? ClientId { get; set; }

    /// <summary>Filled from GoogleOAuth:ClientSecret.</summary>
    public string? ClientSecret { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(CallbackBaseUrl)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(ClientId)
        // The compose files and appsettings carry placeholders until a real client is set.
        && !ClientId.Contains("your-google", StringComparison.OrdinalIgnoreCase)
        && !ClientId.Contains("placeholder", StringComparison.OrdinalIgnoreCase)
        && !ClientId.Contains("not-configured", StringComparison.OrdinalIgnoreCase);

    public string RedirectUri => $"{CallbackBaseUrl!.TrimEnd('/')}/api/tools/google-calendar/callback";

    /// <summary>Null when valid; otherwise why, for startup to fail on.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(CallbackBaseUrl))
        {
            return null;
        }

        if (!Uri.TryCreate(CallbackBaseUrl, UriKind.Absolute, out Uri? uri) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
        {
            return "Tools:GoogleCalendar:CallbackBaseUrl must be an https address with no query (http only for localhost).";
        }

        return null;
    }
}
