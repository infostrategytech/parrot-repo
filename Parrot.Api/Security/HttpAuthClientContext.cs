using Parrot.Application.Auth;

namespace Parrot.Api.Security;

/// <summary>
/// Who's signing in, from the request, for the person's list of signed-in devices (nothing is decided by it):
/// <list type="bullet">
/// <item>X-Yara-Client: web or mobile. Without it, a browser's own request (Google or Facebook sign-in) is web.</item>
/// <item>X-Yara-Device: the device's name as the app gives it ("Samsung SM-S918B").</item>
/// <item>X-Yara-User-Agent: the browser's User-Agent, sent on by the web app (whose own requests come from its server),
/// read as "Chrome on macOS"; without it, the request's own User-Agent.</item>
/// </list>
/// </summary>
public sealed class HttpAuthClientContext(IHttpContextAccessor accessor) : IAuthClientContext
{
    public const string ClientHeader = "X-Yara-Client";
    public const string DeviceHeader = "X-Yara-Device";
    public const string UserAgentHeader = "X-Yara-User-Agent";

    private HttpContext? Context => accessor.HttpContext;

    private string? Header(string name) => Context?.Request.Headers[name].ToString() is { Length: > 0 } value ? value : null;

    private string? BrowserAgent => Header(UserAgentHeader) ?? Context?.Request.Headers.UserAgent.ToString();

    public string Client => Header(ClientHeader)
        ?? (UserAgents.IsBrowser(Context?.Request.Headers.UserAgent.ToString()) ? AuthSessions.WebClient : AuthSessions.UnknownClient);

    public string? DeviceName => Header(DeviceHeader) ?? UserAgents.Describe(BrowserAgent);

    public string? IpAddress => Context?.Connection.RemoteIpAddress?.ToString();
}
