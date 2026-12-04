using System.Reflection;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The backend the real app talks to: the web's own (designer, 1 December 2026: "we are using a unified endpoint for
/// both web and mobile"). A live build can be pointed at another server, such as a test one, with
/// <c>-p:YaraApiUrl=https://…/</c>. Only HTTPS is accepted; anything else falls back to the default.
/// </summary>
public static class MobileBackend
{
    public const string DefaultUrl = "https://api.parrot.irechargetech.com/";

    public static Uri Address { get; } = Read();

    private static Uri Read()
    {
        var configured = typeof(MobileBackend).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "YaraApiUrl")?.Value;
        if (string.IsNullOrWhiteSpace(configured)) return new Uri(DefaultUrl);
        var text = configured.EndsWith('/') ? configured : configured + "/";
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : new Uri(DefaultUrl);
    }
}
