using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Google calls are tried again when Google is busy or unreachable, and only then: a refusal or a bad request comes
// straight back, and after the last try the client gets Google's own answer to read.
public sealed class GoogleRetryPolicyTests
{
    private static readonly TimeSpan[] NoWaits = [TimeSpan.Zero, TimeSpan.Zero];

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"errors":[{"reason":"rateLimitExceeded"}]}}""")]
    public async Task SendAsync_WhenGoogleIsBusy_TriesAgain(HttpStatusCode busy, string body)
    {
        Google google = new((busy, body), (HttpStatusCode.OK, """{"htmlLink":"x"}"""));

        HttpResponseMessage response = await Client(google).PostAsync("https://www.googleapis.com/calendar/v3/calendars/primary/events", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, google.Calls);
        Assert.Equal(["{}", "{}"], google.Bodies);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"errors":[{"reason":"insufficientPermissions"}]}}""")]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")]
    [InlineData(HttpStatusCode.Conflict, "")]
    public async Task SendAsync_WhenGoogleRefuses_ReturnsAtOnceWithItsAnswerReadable(HttpStatusCode refusal, string body)
    {
        Google google = new((refusal, body));

        HttpResponseMessage response = await Client(google).PostAsync("https://oauth2.googleapis.com/token", new StringContent("grant_type=x"));

        Assert.Equal(refusal, response.StatusCode);
        Assert.Equal(1, google.Calls);
        Assert.Equal(body, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SendAsync_ForASignInCode_NeverTriesAgainBecauseACodeWorksOnce()
    {
        Google google = new((HttpStatusCode.ServiceUnavailable, "busy"));

        HttpResponseMessage response = await Client(google).PostAsync("https://oauth2.googleapis.com/token",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "c", ["grant_type"] = "authorization_code" }));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, 1), (response.StatusCode, google.Calls));
    }

    [Fact]
    public async Task SendAsync_WhenGoogleCantBeReached_TriesAgain()
    {
        Google google = new((null, ""), (HttpStatusCode.OK, "{}"));

        HttpResponseMessage response = await Client(google).PostAsync("https://oauth2.googleapis.com/token", new StringContent("x"));

        Assert.Equal((HttpStatusCode.OK, 2), (response.StatusCode, google.Calls));
    }

    [Fact]
    public async Task SendAsync_WhenStillBusyAfterTheLastTry_ReturnsGooglesLastAnswer()
    {
        Google google = new((HttpStatusCode.ServiceUnavailable, "busy"));

        HttpResponseMessage response = await Client(google).PostAsync("https://oauth2.googleapis.com/token", new StringContent("x"));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, 3), (response.StatusCode, google.Calls));
    }

    [Fact]
    public async Task SendAsync_WhenUnreachableEveryTime_Throws()
    {
        Google google = new((null, ""));

        await Assert.ThrowsAsync<HttpRequestException>(() => Client(google).PostAsync("https://oauth2.googleapis.com/token", new StringContent("x")));

        Assert.Equal(3, google.Calls);
    }

    private static HttpClient Client(Google google) => new(new ToolRetryHandler(new GoogleRetryPolicy(), NoWaits) { InnerHandler = google });

    // Answers in order, repeating the last; a null status means it can't be reached.
    private sealed class Google(params (HttpStatusCode? Status, string Body)[] answers) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
            (HttpStatusCode? status, string body) = answers[Math.Min(Calls - 1, answers.Length - 1)];
            if (status is null)
            {
                throw new HttpRequestException("Connection refused.");
            }

            HttpResponseMessage response = new(status.Value) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (status == HttpStatusCode.TooManyRequests)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMilliseconds(1));
            }

            return response;
        }
    }
}
