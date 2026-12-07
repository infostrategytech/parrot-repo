using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Parrot.Api.Security;
using Parrot.Application.Auth;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Settings;

namespace Test.Parrot.Api.Tests.Services.Auth;

// Naming signed-in devices for the person's list: the browser from its User-Agent (sent on by the web app, whose own
// requests come from its server), the phone by its model, and the list as Settings shows it.
public sealed class DeviceNamesTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36", "Chrome on macOS")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0", "Edge on Windows")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1", "Safari on iPhone")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Safari/605.1.15", "Safari on macOS")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0", "Firefox on Linux")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/26.0 Chrome/122.0.0.0 Mobile Safari/537.36", "Samsung Internet on Android")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 OPR/115.0.0.0", "Opera on Windows")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/131.0 Mobile/15E148 Safari/604.1", "Chrome on iPhone")]
    [InlineData("curl/8.7.1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_browser_is_named_as_a_person_would(string? userAgent, string? expected) =>
        Assert.Equal(expected, UserAgents.Describe(userAgent));

    private static HttpAuthClientContext Context(Action<HttpContext> setUp)
    {
        DefaultHttpContext context = new();
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.4");
        setUp(context);
        return new HttpAuthClientContext(new HttpContextAccessor { HttpContext = context });
    }

    private const string Chrome = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    [Fact]
    public void The_web_app_names_the_browser_it_serves_not_its_own_server()
    {
        HttpAuthClientContext client = Context(c =>
        {
            c.Request.Headers["X-Yara-Client"] = "web";
            c.Request.Headers["X-Yara-User-Agent"] = Chrome;
            c.Request.Headers.UserAgent = "";
        });

        Assert.Equal(("web", "Chrome on macOS", "198.51.100.4"), (client.Client, client.DeviceName, client.IpAddress));
    }

    [Fact]
    public void The_phone_names_itself_and_a_browsers_own_request_is_web()
    {
        Assert.Equal(("mobile", "Samsung SM-S918B"), Pair(Context(c =>
        {
            c.Request.Headers["X-Yara-Client"] = "mobile";
            c.Request.Headers["X-Yara-Device"] = "Samsung SM-S918B";
        })));
        // Google or Facebook sign-in: the browser comes to the API itself.
        Assert.Equal(("web", "Chrome on macOS"), Pair(Context(c => c.Request.Headers.UserAgent = Chrome)));
        Assert.Equal(("unknown", null), Pair(Context(c => c.Request.Headers.UserAgent = "curl/8.7.1")));

        static (string, string?) Pair(HttpAuthClientContext c) => (c.Client, c.DeviceName);
    }

    [Fact]
    public void Settings_shows_a_browser_as_browser_on_system_and_a_phone_by_its_model()
    {
        DateTime used = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);
        Guid id = Guid.NewGuid();

        AccountSession web = ApiAccountSecurity.ToSession(new(id, "web", "Chrome on macOS", "203.0.113.7", used, used, used.AddDays(30), true));
        AccountSession phone = ApiAccountSecurity.ToSession(new(id, "mobile", "Samsung SM-S918B", null, used, used, used.AddDays(30), false));
        AccountSession nameless = ApiAccountSecurity.ToSession(new(id, "unknown", null, null, used, used, used.AddDays(30), false));

        Assert.Equal((id.ToString(), "Chrome", "macOS", false, true, new DateTimeOffset(used)), (web.Id, web.Browser, web.Device, web.Mobile, web.Current, web.LastActiveAt));
        Assert.Equal(("yára app", "Samsung SM-S918B", true), (phone.Browser, phone.Device, phone.Mobile));
        Assert.Equal(("a browser", "the web"), (nameless.Browser, nameless.Device));
    }

    [Fact]
    public async Task Settings_reads_and_signs_out_sessions_as_the_signed_in_person()
    {
        Recorder api = new("""[{"id":"4f9d2c8e-1a2b-4c3d-8e9f-0a1b2c3d4e5f","client":"web","deviceName":"Chrome on macOS","ipAddress":null,"signedInAt":"2026-12-04T09:00:00Z","lastUsedAt":"2026-12-04T09:00:00Z","expiresAt":"2027-01-03T09:00:00Z","current":true}]""");
        AuthState auth = new();
        auth.SetUser(new AuthResponse { UserId = "user-1", Token = "access-token", Email = "a@example.com", ExpiresAt = DateTime.UtcNow.AddMinutes(15) });
        ApiAccountSecurity security = new(new HttpClient(api) { BaseAddress = new Uri("http://api.test/") }, auth);

        AccountSecurityInfo info = await security.ReadAsync();
        await security.RevokeSessionAsync("abc");
        await security.RevokeOtherSessionsAsync();

        Assert.True(security.Available);
        Assert.False(security.TwoFactorAvailable);
        Assert.Equal(("Chrome", true), (Assert.Single(info.Sessions).Browser, info.Sessions[0].Current));
        Assert.Equal(["GET /api/auth/sessions", "DELETE /api/auth/sessions/abc", "POST /api/auth/sessions/sign-out-others"], api.Calls);
        Assert.All(api.Tokens, token => Assert.Equal("access-token", token));
        await Assert.ThrowsAsync<SecurityOperationException>(() => security.BeginSetupAsync("password"));
    }

    private sealed class Recorder(string list) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public List<string?> Tokens { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            Tokens.Add(request.Headers.Authorization?.Parameter);
            return Task.FromResult(request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(list, Encoding.UTF8, "application/json") }
                : request.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"signedOut":1}""", Encoding.UTF8, "application/json") });
        }
    }
}
