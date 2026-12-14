namespace Parrot.Application.Tools;

/// <summary>
/// Connecting Cal.com. Off unless Tools:CalCom:Enabled is true. The app needs its own OAuth client, made at
/// app.cal.com/settings/developer/oauth and approved by Cal.com. Cal.com returns the person to the web app's callback
/// page, which finishes the sign-in with their own session. Anything missing or wrong never stops the API: Cal.com
/// simply can't be connected, the Tools page shows "Coming soon", and the startup log says why (Missing).
/// </summary>
public sealed class CalComSettings
{
    public const string SectionName = "Tools:CalCom";

    /// <summary>The page Cal.com sends the browser back to, under the web app.</summary>
    public const string CallbackPath = "/dashboard/tools/cal-com/callback";

    /// <summary>What Parrot asks for: who the account is, its services, and (from the booking phases) its bookings.
    /// Asked for together so a business never has to sign in again when booking arrives.</summary>
    public const string Scopes = "PROFILE_READ EVENT_TYPE_READ BOOKING_READ BOOKING_WRITE";

    public bool Enabled { get; set; }

    /// <summary>Filled from Tools:CalCom:ClientId.</summary>
    public string? ClientId { get; set; }

    /// <summary>Filled from Tools:CalCom:ClientSecret.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Filled from FrontendSettings:BaseUrl.</summary>
    public string? WebBaseUrl { get; set; }

    public bool IsConfigured => Missing() is null;

    public string? Missing()
    {
        if (!Enabled) return $"{SectionName}:Enabled is not true";
        if (string.IsNullOrWhiteSpace(ClientId) || LooksPlaceholder(ClientId)) return $"{SectionName}:ClientId is not set to a real Cal.com client";
        if (string.IsNullOrWhiteSpace(ClientSecret) || LooksPlaceholder(ClientSecret)) return $"{SectionName}:ClientSecret is not set";
        return Problem();
    }

    public string RedirectUri => $"{WebBaseUrl!.TrimEnd('/')}{CallbackPath}";

    public string? Problem()
    {
        if (!Uri.TryCreate(WebBaseUrl, UriKind.Absolute, out Uri? uri) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IsLocal(uri))))
        {
            return "FrontendSettings:BaseUrl is not an https address with no query (http only on this machine)";
        }

        return null;
    }

    private static bool LooksPlaceholder(string value) =>
        value.Contains("your-cal", StringComparison.OrdinalIgnoreCase)
        || value.Contains("placeholder", StringComparison.OrdinalIgnoreCase)
        || value.Contains("not-configured", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocal(Uri uri) => uri.IsLoopback || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
