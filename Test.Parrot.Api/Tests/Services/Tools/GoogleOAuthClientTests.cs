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
        CallbackBaseUrl = "https://api.example.test",
        ClientId = "123-abc.apps.googleusercontent.com",
        ClientSecret = "controlled-secret",
    };

    [Fact]
    public async Task ExchangeCodeAsync_SendsTheCodeVerifierAndRedirectAndReadsTokenScopesAndEmail()
    {
        string idToken = "header." + Base64Url("""{"email":"owner@business.test","sub":"1"}""") + ".signature";
        ControlledHandler handler = new(HttpStatusCode.OK,
            $$"""{"access_token":"access-1","refresh_token":"refresh-1","scope":"openid {{ToolSetupService.EventsScope}} email","id_token":"{{idToken}}"}""");

        GoogleGrant grant = await Client(handler).ExchangeCodeAsync("code-1", "verifier-1", "https://api.example.test/api/tools/google-calendar/callback", default);

        Assert.Equal("https://oauth2.googleapis.com/token", handler.Url);
        Assert.Contains("code=code-1", handler.Body);
        Assert.Contains("code_verifier=verifier-1", handler.Body);
        Assert.Contains("grant_type=authorization_code", handler.Body);
        Assert.Contains("redirect_uri=https%3A%2F%2Fapi.example.test%2Fapi%2Ftools%2Fgoogle-calendar%2Fcallback", handler.Body);
        Assert.Equal(("refresh-1", "owner@business.test"), (grant.RefreshToken, grant.Email));
        Assert.Contains(ToolSetupService.EventsScope, grant.Scopes);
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

    [Fact]
    public async Task RevokeAsync_PostsTheTokenToGooglesRevokeEndpoint()
    {
        ControlledHandler handler = new(HttpStatusCode.OK, string.Empty);

        await Client(handler).RevokeAsync("refresh-1", default);

        Assert.Equal(("https://oauth2.googleapis.com/revoke", "token=refresh-1"), (handler.Url, handler.Body));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("https://api.example.test", false)]
    [InlineData("http://localhost:5222", false)]
    [InlineData("http://api.example.test", true)]
    [InlineData("https://api.example.test/?x=1", true)]
    public void Problem_OnlyAcceptsHttpsOrLocalhostWithoutAQuery(string? callbackBaseUrl, bool refused) =>
        Assert.Equal(refused, new GoogleCalendarSettings { CallbackBaseUrl = callbackBaseUrl }.Problem() is not null);

    [Theory]
    [InlineData("your-google-client-id.apps.googleusercontent.com")]
    [InlineData("local-placeholder.apps.googleusercontent.com")]
    [InlineData("not-configured.apps.googleusercontent.com")]
    public void IsConfigured_WithAPlaceholderClient_IsFalse(string clientId) =>
        Assert.False(new GoogleCalendarSettings { CallbackBaseUrl = "https://api.example.test", ClientId = clientId, ClientSecret = "s" }.IsConfigured);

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
