using System.Net.Http.Headers;

namespace Parrot.Web.Services;

/// <summary>
/// The browser this circuit serves, as its first request named it (App passes its User-Agent to Routes). The web app's
/// calls to the API come from this server, so the API can't see the browser; this lets a sign-in be listed as
/// "Chrome on macOS" rather than this server (X-Yara-User-Agent, read by the API's HttpAuthClientContext).
/// </summary>
public sealed class BrowserDevice
{
    public const string Header = "X-Yara-User-Agent";

    public string? UserAgent { get; set; }
}

/// <summary>Sends the browser's User-Agent on with every API call made for this circuit.</summary>
public sealed class BrowserDeviceHandler(BrowserDevice device) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (device.UserAgent is { Length: > 0 and <= 512 } agent && !request.Headers.Contains(BrowserDevice.Header))
        {
            request.Headers.TryAddWithoutValidation(BrowserDevice.Header, agent);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
