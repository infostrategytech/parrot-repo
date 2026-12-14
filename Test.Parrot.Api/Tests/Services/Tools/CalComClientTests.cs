using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Parrot.Application.Tools;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Cal.com's API v2 as Parrot calls it: the code goes with the client's secret and no PKCE verifier, each endpoint
// gets the cal-api-version it was written for, answers wrapped in { status, data } are read, and a refusal never
// carries Cal.com's body (it can echo a token or account details) into the error.
public sealed class CalComClientTests
{
    private static readonly CalComSettings Settings = new()
    {
        Enabled = true,
        WebBaseUrl = "https://app.example.test",
        ClientId = "cal-client-1",
        ClientSecret = "controlled-cal-secret",
    };

    [Fact]
    public async Task ExchangeCodeAsync_SendsTheCodeSecretAndRedirectWithoutAVerifierAndReadsTheTokens()
    {
        ControlledHandler handler = new(HttpStatusCode.OK,
            """{"access_token":"access-1","refresh_token":"refresh-1","expires_in":1800,"scope":"PROFILE_READ EVENT_TYPE_READ"}""");

        CalComGrant grant = await OAuth(handler).ExchangeCodeAsync("code-1", "https://app.example.test/dashboard/tools/cal-com/callback", default);

        ControlledHandler.Sent sent = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, "https://api.cal.com/v2/auth/oauth2/token"), (sent.Method, sent.Url));
        Assert.Contains("grant_type=authorization_code", sent.Body);
        Assert.Contains("code=code-1", sent.Body);
        Assert.DoesNotContain("code_verifier", sent.Body);
        Assert.Contains("client_id=cal-client-1", sent.Body);
        Assert.Contains("client_secret=controlled-cal-secret", sent.Body);
        Assert.Contains("redirect_uri=https%3A%2F%2Fapp.example.test%2Fdashboard%2Ftools%2Fcal-com%2Fcallback", sent.Body);
        Assert.Equal(("access-1", "refresh-1", TimeSpan.FromMinutes(30)), (grant.AccessToken, grant.RefreshToken, grant.Lifetime));
        Assert.Equal(["PROFILE_READ", "EVENT_TYPE_READ"], grant.Scopes);
    }

    [Fact]
    public async Task ExchangeCodeAsync_ReadsTokensWrappedInData()
    {
        ControlledHandler handler = new(HttpStatusCode.OK, """{"status":"success","data":{"access_token":"access-1","refresh_token":"refresh-1"}}""");

        CalComGrant grant = await OAuth(handler).ExchangeCodeAsync("code-1", "https://app.example.test/cb", default);

        Assert.Equal(("access-1", "refresh-1"), (grant.AccessToken, grant.RefreshToken));
    }

    [Fact]
    public async Task ExchangeCodeAsync_WhenCalComRefuses_ThrowsWithItsErrorCodeButNotItsBody()
    {
        ControlledHandler handler = new(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"code_invalid_or_expired refresh-secret-echo"}""");

        CalComOAuthException error = await Assert.ThrowsAsync<CalComOAuthException>(() =>
            OAuth(handler).ExchangeCodeAsync("code-1", "https://app.example.test/cb", default));

        Assert.Contains("invalid_grant", error.Message);
        Assert.DoesNotContain("refresh-secret-echo", error.Message);
    }

    [Fact]
    public async Task ExchangeCodeAsync_WithoutARefreshToken_Throws()
    {
        ControlledHandler handler = new(HttpStatusCode.OK, """{"access_token":"access-1"}""");

        await Assert.ThrowsAsync<CalComOAuthException>(() => OAuth(handler).ExchangeCodeAsync("code-1", "https://app.example.test/cb", default));
    }

    [Fact]
    public async Task GetCurrentUserAsync_SendsTheTokenAndReadsUsernameEmailAndTimeZone()
    {
        ControlledHandler handler = new(HttpStatusCode.OK,
            """{"status":"success","data":{"id":7,"username":"ada-shop","email":"owner@business.test","timeZone":"Africa/Lagos"}}""");

        CalComUser user = await Api(handler).GetCurrentUserAsync("access-1", default);

        ControlledHandler.Sent sent = Assert.Single(handler.Requests);
        Assert.Equal(("https://api.cal.com/v2/me", "Bearer access-1"), (sent.Url, sent.Authorization));
        Assert.Equal(new CalComUser("ada-shop", "owner@business.test", "Africa/Lagos"), user);
    }

    [Fact]
    public async Task GetCurrentUserAsync_ForAnAccountWithNoUsername_Throws()
    {
        ControlledHandler handler = new(HttpStatusCode.OK, """{"status":"success","data":{"email":"owner@business.test"}}""");

        CalComException error = await Assert.ThrowsAsync<CalComException>(() => Api(handler).GetCurrentUserAsync("access-1", default));

        Assert.Equal(CalComFailure.Failed, error.Failure);
    }

    [Fact]
    public async Task GetEventTypesAsync_AsksByUsernameWithItsApiVersionAndReadsEachService()
    {
        ControlledHandler handler = new(HttpStatusCode.OK, """
            {"status":"success","data":[
              {"id":101,"title":"Consultation","slug":"consultation","lengthInMinutes":30,"bookingUrl":"https://cal.com/ada-shop/consultation","hidden":false},
              {"id":102,"title":"Fitting","slug":"fitting","lengthInMinutes":60,"hidden":true},
              {"title":"No id, skipped"}
            ]}
            """);

        IReadOnlyList<CalComEventType> types = await Api(handler).GetEventTypesAsync("access-1", "ada shop", default);

        ControlledHandler.Sent sent = Assert.Single(handler.Requests);
        Assert.Equal("https://api.cal.com/v2/event-types?username=ada%20shop", sent.Url);
        Assert.Equal(CalComClient.EventTypesVersion, sent.ApiVersion);
        Assert.Equal(
            [
                new CalComEventType(101, "consultation", "Consultation", 30, "https://cal.com/ada-shop/consultation", false),
                new CalComEventType(102, "fitting", "Fitting", 60, "https://cal.com/ada%20shop/fitting", true),
            ],
            types);
    }

    [Fact]
    public async Task GetEventTypesAsync_IgnoresABookingUrlThatIsNotHttps()
    {
        ControlledHandler handler = new(HttpStatusCode.OK,
            """{"status":"success","data":[{"id":101,"title":"Consultation","slug":"consultation","bookingUrl":"javascript:alert(1)"}]}""");

        IReadOnlyList<CalComEventType> types = await Api(handler).GetEventTypesAsync("access-1", "ada-shop", default);

        Assert.Equal("https://cal.com/ada-shop/consultation", Assert.Single(types).BookingUrl);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CalComFailure.TokenRejected)]
    [InlineData(HttpStatusCode.Forbidden, CalComFailure.AccessLost)]
    [InlineData(HttpStatusCode.TooManyRequests, CalComFailure.Busy)]
    [InlineData(HttpStatusCode.BadGateway, CalComFailure.Busy)]
    [InlineData(HttpStatusCode.BadRequest, CalComFailure.Failed)]
    public async Task GetEventTypesAsync_WhenCalComRefuses_SaysWhyWithoutItsBody(HttpStatusCode status, CalComFailure failure)
    {
        ControlledHandler handler = new(status, """{"status":"error","error":{"message":"owner@business.test secret-echo"}}""");

        CalComException error = await Assert.ThrowsAsync<CalComException>(() => Api(handler).GetEventTypesAsync("access-1", "ada-shop", default));

        Assert.Equal(failure, error.Failure);
        Assert.DoesNotContain("secret-echo", error.Message);
        Assert.DoesNotContain("owner@business.test", error.Message);
    }

    [Theory]
    [InlineData("https://app.example.test", false)]
    [InlineData("http://localhost:5255", false)]
    [InlineData(null, true)]
    [InlineData("http://app.example.test", true)]
    public void Problem_NeedsAnHttpsWebAddressOrThisMachine(string? webBaseUrl, bool refused) =>
        Assert.Equal(refused, new CalComSettings { WebBaseUrl = webBaseUrl }.Problem() is not null);

    [Fact]
    public void Missing_WhenTheClientIsAPlaceholder_SaysSo() =>
        Assert.NotNull(new CalComSettings { Enabled = true, ClientId = "placeholder", ClientSecret = "s", WebBaseUrl = "https://app.example.test" }.Missing());

    [Fact]
    public void RedirectUri_IsTheWebAppsCallbackPage() =>
        Assert.Equal("https://app.example.test/dashboard/tools/cal-com/callback", new CalComSettings { WebBaseUrl = "https://app.example.test/" }.RedirectUri);

    private static CalComOAuthClient OAuth(ControlledHandler handler) => new(new HttpClient(handler), Options.Create(Settings));

    private static CalComClient Api(ControlledHandler handler) => new(new HttpClient(handler));

    private sealed class ControlledHandler(HttpStatusCode status, string reply) : HttpMessageHandler
    {
        public sealed record Sent(HttpMethod Method, string Url, string? Authorization, string? ApiVersion, string Body);

        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            string? version = request.Headers.TryGetValues("cal-api-version", out IEnumerable<string>? values) ? values.Single() : null;
            Requests.Add(new Sent(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), version, body));
            return new HttpResponseMessage(status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }
}
