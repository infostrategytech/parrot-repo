using Parrot.Api.Security;
using Parrot.Application.Auth;

namespace Parrot.Api.Middleware;

/// <summary>
/// Which app a request came from: "web" (the website), "mobile" (the phone app) or "unknown" (anything else: a script,
/// a webhook, an old client). Read from X-Yara-Client, which both apps send on every call; only these three values
/// are ever used, so a header can't mint new log or metric values.
/// </summary>
public static class RequestClients
{
    public static string Of(HttpContext context) => context.Request.Headers[HttpAuthClientContext.ClientHeader].ToString() switch
    {
        AuthSessions.WebClient => AuthSessions.WebClient,
        AuthSessions.MobileClient => AuthSessions.MobileClient,
        _ => AuthSessions.UnknownClient,
    };
}
