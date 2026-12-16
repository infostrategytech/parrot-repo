using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Parrot.Application.Tools;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Google's token endpoints as Parrot calls them: the PKCE verifier and redirect go with the code, the account email
// is read from the ID token, and a refusal never carries Google's body (it can echo a token) into the error.
public sealed class GoogleOAuthClientTests
{
    private static readonly GoogleCalendarSettings Settings = new()
    {
        Enabled = true,
        WebBaseUrl = "https://app.example.test",
        ClientId = "123-abc.apps.googleusercontent.com",
        ClientSecret = "controlled-secret",
    };

    [Fact]
    public async Task ExchangeCodeAsync_SendsTheCodeVerifierAndRedirectAndReadsTokenScopesAndEmail()
    {
        string idToken = "header." + Base64Url("""{"email":"owner@business.test","sub":"1"}""") + ".signature";
        ControlledHandler handler = new(HttpStatusCode.OK,
            $$"""{"access_token":"access-1","refresh_token":"refresh-1","scope":"openid {{GoogleCalendarConnector.EventsScope}} email","id_token":"{{idToken}}"}""");

        GoogleGrant grant = await Client(handler).ExchangeCodeAsync("code-1", "verifier-1", "https://api.example.test/api/tools/google-calendar/callback", default);

        Assert.Equal("https://oauth2.googleapis.com/token", handler.Url);
        Assert.Contains("code=code-1", handler.Body);
        Assert.Contains("code_verifier=verifier-1", handler.Body);
        Assert.Contains("grant_type=authorization_code", handler.Body);
        Assert.Contains("redirect_uri=https%3A%2F%2Fapi.example.test%2Fapi%2Ftools%2Fgoogle-calendar%2Fcallback", handler.Body);
        Assert.Equal(("refresh-1", "owner@business.test"), (grant.RefreshToken, grant.Email));
        Assert.Contains(GoogleCalendarConnector.EventsScope, grant.Scopes);
    }

    [Fact]
    public async Task ExchangeCodeAsync_WhenGoogleRefuses_ThrowsWithItsErrorCodeButNotItsBody()
    {
        ControlledHandler handler = new(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Bad code refresh-secret-echo"}""");

        // invalid_grant comes back as its narrower kind; the sign-in treats every GoogleOAuthException the same.
        GoogleOAuthException error = await Assert.ThrowsAnyAsync<GoogleOAuthException>(() =>
            Client(handler).ExchangeCodeAsync("code-1", "verifier-1", "https://api.example.test/cb", default));

        Assert.Contains("invalid_grant", error.Message);
        Assert.DoesNotContain("refresh-secret-echo", error.Message);
    }

    [Theory]
    [InlineData("https://app.example.test", false)]
    [InlineData("http://localhost:5255", false)]
    [InlineData("http://parrot-web.dev.localhost:5255", false)]
    [InlineData(null, true)]
    [InlineData("http://app.example.test", true)]
    [InlineData("https://app.example.test/?x=1", true)]
    public void Problem_NeedsAnHttpsWebAddressOrThisMachine(string? webBaseUrl, bool refused) =>
        Assert.Equal(refused, new GoogleCalendarSettings { WebBaseUrl = webBaseUrl }.Problem() is not null);

    [Theory]
    [InlineData(false, "123-abc.apps.googleusercontent.com", "s", "https://app.example.test", "Tools:GoogleCalendar:Enabled is not true")]
    [InlineData(true, "not-configured.apps.googleusercontent.com", "s", "https://app.example.test", "GoogleOAuth:ClientId is not set to a real Google client")]
    [InlineData(true, "123-abc.apps.googleusercontent.com", "not-configured", "https://app.example.test", "GoogleOAuth:ClientSecret is not set")]
    [InlineData(true, "123-abc.apps.googleusercontent.com", "s", "http://app.example.test", "FrontendSettings:BaseUrl is not an https address with no query (http only on this machine)")]
    [InlineData(true, "123-abc.apps.googleusercontent.com", "s", "https://app.example.test", null)]
    public void Missing_SaysTheFirstThingStoppingItForTheStartupLog(bool enabled, string clientId, string secret, string webBaseUrl, string? reason)
    {
        GoogleCalendarSettings settings = new() { Enabled = enabled, ClientId = clientId, ClientSecret = secret, WebBaseUrl = webBaseUrl };

        Assert.Equal(reason, settings.Missing());
        Assert.Equal(reason is null, settings.IsConfigured);
    }

    [Theory]
    [InlineData("your-google-client-id.apps.googleusercontent.com")]
    [InlineData("local-placeholder.apps.googleusercontent.com")]
    [InlineData("not-configured.apps.googleusercontent.com")]
    public void IsConfigured_WithAPlaceholderClient_IsFalse(string clientId) =>
        Assert.False(new GoogleCalendarSettings { Enabled = true, WebBaseUrl = "https://app.example.test", ClientId = clientId, ClientSecret = "s" }.IsConfigured);

    [Fact]
    public void IsConfigured_WhenOff_IsFalseEvenWithARealClient() =>
        Assert.False(new GoogleCalendarSettings { WebBaseUrl = "https://app.example.test", ClientId = "123-abc.apps.googleusercontent.com", ClientSecret = "s" }.IsConfigured);

    [Fact]
    public void RedirectUri_IsTheWebAppsCallbackPage() =>
        Assert.Equal("https://app.example.test/dashboard/tools/google-calendar/callback", new GoogleCalendarSettings { WebBaseUrl = "https://app.example.test/" }.RedirectUri);

    private static GoogleOAuthClient Client(ControlledHandler handler) => new(new HttpClient(handler), Options.Create(Settings));

    private static string Base64Url(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class ControlledHandler(HttpStatusCode status, string reply) : HttpMessageHandler
    {
        public string? Url { get; private set; }

        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri!.ToString();
            Body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }
}
