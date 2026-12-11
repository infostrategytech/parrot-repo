using Parrot.Application.Auth;

namespace Parrot.Api.Security;

/// <summary>
/// Who's signing in, from the request: X-Yara-Client (web or mobile) and X-Yara-Device (the device's name, e.g.
/// "Pixel 8"), falling back to the User-Agent, and the caller's address. Only shown to the person in their list of
/// sessions; nothing is decided by it.
/// </summary>
public sealed class HttpAuthClientContext(IHttpContextAccessor accessor) : IAuthClientContext
{
    public const string ClientHeader = "X-Yara-Client";
    public const string DeviceHeader = "X-Yara-Device";

    private HttpContext? Context => accessor.HttpContext;

    public string Client => Context?.Request.Headers[ClientHeader].ToString() is { Length: > 0 } client ? client : AuthSessions.UnknownClient;

    public string? DeviceName =>
        Context?.Request.Headers[DeviceHeader].ToString() is { Length: > 0 } device ? device
        : Context?.Request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent
        : null;

    public string? IpAddress => Context?.Connection.RemoteIpAddress?.ToString();

    public string? UserId => Context?.User.UserId();
}
