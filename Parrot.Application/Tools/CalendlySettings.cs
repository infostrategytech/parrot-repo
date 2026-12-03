namespace Parrot.Application.Tools;

/// <summary>
/// Connecting Calendly. Off unless Tools:Calendly:Enabled is true. The app needs its own OAuth client (separate from
/// Google login) registered at developer.calendly.com. Calendly returns the person to the web app's callback page, which
/// finishes the sign-in with their own session. Anything missing or wrong never stops the API: Calendly simply can't be
/// connected, the Tools page shows "Coming soon", and the startup log says why (Missing).
/// </summary>
public sealed class CalendlySettings
{
    public const string SectionName = "Tools:Calendly";

    /// <summary>The page Calendly sends the browser back to, under the web app.</summary>
    public const string CallbackPath = "/dashboard/tools/calendly/callback";

    public bool Enabled { get; set; }

    /// <summary>Filled from Tools:Calendly:ClientId.</summary>
    public string? ClientId { get; set; }

    /// <summary>Filled from Tools:Calendly:ClientSecret.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Filled from FrontendSettings:BaseUrl.</summary>
    public string? WebBaseUrl { get; set; }

    public bool IsConfigured => Missing() is null;

    public string? Missing()
    {
        if (!Enabled) return $"{SectionName}:Enabled is not true";
        if (string.IsNullOrWhiteSpace(ClientId) || LooksPlaceholder(ClientId)) return $"{SectionName}:ClientId is not set to a real Calendly client";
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
        value.Contains("your-calendly", StringComparison.OrdinalIgnoreCase)
        || value.Contains("placeholder", StringComparison.OrdinalIgnoreCase)
        || value.Contains("not-configured", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocal(Uri uri) => uri.IsLoopback || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
