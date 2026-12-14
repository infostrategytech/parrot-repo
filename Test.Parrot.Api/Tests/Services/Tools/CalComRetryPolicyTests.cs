using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// A Cal.com call is tried again only when sending it twice can't do anything twice: a rate limit (Cal.com did
// nothing), or a busy answer to a read or a cancel. A booking, a move or a token call that may have gone through
// comes straight back, so the booking service's own recovery (or the owner) decides.
public sealed class CalComRetryPolicyTests
{
    private static readonly TimeSpan[] NoWaits = [TimeSpan.Zero, TimeSpan.Zero];

    [Theory]
    [InlineData("https://api.cal.com/v2/bookings")]
    [InlineData("https://api.cal.com/v2/auth/oauth2/token")]
    [InlineData("https://api.cal.com/v2/bookings/uid-1/reschedule")]
    public async Task SendAsync_WhenRateLimited_TriesAnyCallAgain(string url)
    {
        CalCom calCom = new(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);

        HttpResponseMessage response = await Client(calCom).PostAsync(url, new StringContent("{\"start\":\"x\"}"));

        Assert.Equal((HttpStatusCode.OK, 2), (response.StatusCode, calCom.Calls));
        Assert.Equal(["{\"start\":\"x\"}", "{\"start\":\"x\"}"], calCom.Bodies);
    }

    [Theory]
    [InlineData("https://api.cal.com/v2/slots?eventTypeId=1")]
    [InlineData("https://api.cal.com/v2/bookings?eventTypeId=1")]
    [InlineData("https://api.cal.com/v2/bookings/uid-1")]
    public async Task SendAsync_WhenBusyOnARead_TriesAgain(string url)
    {
        CalCom calCom = new(HttpStatusCode.BadGateway, null, HttpStatusCode.OK);

        HttpResponseMessage response = await Client(calCom).GetAsync(url);

        Assert.Equal((HttpStatusCode.OK, 3), (response.StatusCode, calCom.Calls));
    }

    [Fact]
    public async Task SendAsync_WhenBusyOnACancel_TriesAgain()
    {
        CalCom calCom = new(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);

        HttpResponseMessage response = await Client(calCom).PostAsync("https://api.cal.com/v2/bookings/uid-1/cancel", new StringContent("{}"));

        Assert.Equal((HttpStatusCode.OK, 2), (response.StatusCode, calCom.Calls));
    }

    [Theory]
    [InlineData("https://api.cal.com/v2/bookings")]
    [InlineData("https://api.cal.com/v2/bookings/uid-1/reschedule")]
    [InlineData("https://api.cal.com/v2/auth/oauth2/token")]
    public async Task SendAsync_WhenBusyOnSomethingThatMayHaveGoneThrough_NeverSendsItTwice(string url)
    {
        CalCom busy = new(HttpStatusCode.BadGateway);
        CalCom unreachable = new((HttpStatusCode?)null);

        HttpResponseMessage response = await Client(busy).PostAsync(url, new StringContent("{}"));
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(unreachable).PostAsync(url, new StringContent("{}")));

        Assert.Equal((HttpStatusCode.BadGateway, 1, 1), (response.StatusCode, busy.Calls, unreachable.Calls));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task SendAsync_WhenCalComRefuses_ReturnsAtOnceWithItsAnswerReadable(HttpStatusCode refusal)
    {
        CalCom calCom = new(refusal);

        HttpResponseMessage response = await Client(calCom).GetAsync("https://api.cal.com/v2/bookings/uid-1");

        Assert.Equal((refusal, 1), (response.StatusCode, calCom.Calls));
        Assert.Equal("answer", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SendAsync_WhenStillRateLimitedAfterTheLastTry_ReturnsCalComsLastAnswer()
    {
        CalCom calCom = new(HttpStatusCode.TooManyRequests);

        HttpResponseMessage response = await Client(calCom).GetAsync("https://api.cal.com/v2/me");

        Assert.Equal((HttpStatusCode.TooManyRequests, 3), (response.StatusCode, calCom.Calls));
    }

    private static HttpClient Client(CalCom calCom) => new(new ToolRetryHandler(new CalComRetryPolicy(), NoWaits) { InnerHandler = calCom });

    // Answers in order, repeating the last; a null status means it can't be reached.
    private sealed class CalCom(params HttpStatusCode?[] answers) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
            HttpStatusCode? status = answers[Math.Min(Calls - 1, answers.Length - 1)];
            if (status is null)
            {
                throw new HttpRequestException("Connection refused.");
            }

            HttpResponseMessage response = new(status.Value) { Content = new StringContent("answer", Encoding.UTF8, "application/json") };
            if (status == HttpStatusCode.TooManyRequests)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMilliseconds(1));
            }

            return response;
        }
    }
}
