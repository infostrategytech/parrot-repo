using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Parrot.Application.Tools;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Google Calendar's events API as Parrot calls it: the event goes to the main calendar with Parrot's id and a
// wall-clock time in the business's zone; a retry that finds the event already there returns it; and each refusal
// becomes "reconnect" or "try again" without Google's words in the message.
public sealed class GoogleCalendarClientTests
{
    private static readonly GoogleCalendarEvent Event = new("0f8fad5bd9cb469fa16570867728950e", "Appointment with Ada", "Bring swatches",
        new DateTime(2026, 12, 2, 10, 0, 0), new DateTime(2026, 12, 2, 11, 0, 0), "Africa/Lagos");

    [Fact]
    public async Task InsertEventAsync_PostsToTheMainCalendarWithTheIdAndTheBusinessesZone()
    {
        ControlledHandler handler = new((HttpStatusCode.OK, """{"id":"0f8f","htmlLink":"https://www.google.com/calendar/event?eid=abc"}"""));

        string? link = await new GoogleCalendarClient(new HttpClient(handler)).InsertEventAsync("access-1", Event, default);

        (HttpMethod method, string url, string? token, string body) = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, "https://www.googleapis.com/calendar/v3/calendars/primary/events", "access-1"), (method, url, token));
        using JsonDocument sent = JsonDocument.Parse(body);
        Assert.Equal("0f8fad5bd9cb469fa16570867728950e", sent.RootElement.GetProperty("id").GetString());
        Assert.Equal("2026-12-02T10:00:00", sent.RootElement.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("Africa/Lagos", sent.RootElement.GetProperty("end").GetProperty("timeZone").GetString());
        Assert.False(sent.RootElement.TryGetProperty("attendees", out _));
        Assert.Equal("https://www.google.com/calendar/event?eid=abc", link);
    }

    [Fact]
    public async Task InsertEventAsync_WhenTheEventIsAlreadyThere_ReturnsItsLink()
    {
        ControlledHandler handler = new(
            (HttpStatusCode.Conflict, """{"error":{"errors":[{"reason":"duplicate"}]}}"""),
            (HttpStatusCode.OK, """{"htmlLink":"https://www.google.com/calendar/event?eid=same"}"""));

        string? link = await new GoogleCalendarClient(new HttpClient(handler)).InsertEventAsync("access-1", Event, default);

        Assert.Equal("https://www.google.com/calendar/event?eid=same", link);
        Assert.Equal((HttpMethod.Get, "https://www.googleapis.com/calendar/v3/calendars/primary/events/0f8fad5bd9cb469fa16570867728950e"),
            (handler.Requests[1].Method, handler.Requests[1].Url));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authError", GoogleCalendarFailure.TokenRejected)]
    [InlineData(HttpStatusCode.Forbidden, "insufficientPermissions", GoogleCalendarFailure.AccessLost)]
    [InlineData(HttpStatusCode.Forbidden, "rateLimitExceeded", GoogleCalendarFailure.Busy)]
    [InlineData(HttpStatusCode.TooManyRequests, "rateLimitExceeded", GoogleCalendarFailure.Busy)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "backendError", GoogleCalendarFailure.Busy)]
    [InlineData(HttpStatusCode.BadRequest, "invalid", GoogleCalendarFailure.Failed)]
    public async Task InsertEventAsync_WhenGoogleRefuses_SaysWhyWithoutItsWords(HttpStatusCode status, string reason, GoogleCalendarFailure expected)
    {
        ControlledHandler handler = new((status, $$$"""{"error":{"message":"Appointment with Ada failed","errors":[{"reason":"{{{reason}}}"}]}}"""));

        GoogleCalendarException error = await Assert.ThrowsAsync<GoogleCalendarException>(() =>
            new GoogleCalendarClient(new HttpClient(handler)).InsertEventAsync("access-1", Event, default));

        Assert.Equal(expected, error.Failure);
        Assert.DoesNotContain("Ada", error.Message);
    }

    private static readonly DateTime From = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ListBusyPeriodsAsync_ReadsTheMainCalendarsEventsInTheWindow()
    {
        // freeBusy needs a permission Parrot doesn't ask for; the events list works with calendar.events(.owned).
        ControlledHandler handler = new((HttpStatusCode.OK, """
            {"timeZone":"Africa/Lagos","items":[{"status":"confirmed","start":{"dateTime":"2026-12-10T10:30:00+01:00"},"end":{"dateTime":"2026-12-10T11:30:00+01:00"}}]}
            """));

        IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await new GoogleCalendarClient(new HttpClient(handler)).ListBusyPeriodsAsync("access-1", From, To, default);

        (HttpMethod method, string url, string? token, _) = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Get, "access-1"), (method, token));
        Assert.StartsWith("https://www.googleapis.com/calendar/v3/calendars/primary/events?", url);
        Assert.Contains("timeMin=2026-12-10T09%3A00%3A00Z", url);
        Assert.Contains("timeMax=2026-12-10T10%3A00%3A00Z", url);
        Assert.Contains("singleEvents=true", url);
        Assert.DoesNotContain("summary", url);
        Assert.Equal((new DateTime(2026, 12, 10, 9, 30, 0), To), Assert.Single(busy));
    }

    [Fact]
    public async Task ListBusyPeriodsAsync_LeavesOutEventsThatDontMakeTheCalendarBusy()
    {
        ControlledHandler handler = new((HttpStatusCode.OK, """
            {"timeZone":"UTC","items":[
              {"status":"cancelled","start":{"dateTime":"2026-12-10T09:00:00Z"},"end":{"dateTime":"2026-12-10T10:00:00Z"}},
              {"status":"confirmed","transparency":"transparent","start":{"dateTime":"2026-12-10T09:00:00Z"},"end":{"dateTime":"2026-12-10T10:00:00Z"}},
              {"status":"confirmed","eventType":"workingLocation","start":{"dateTime":"2026-12-10T09:00:00Z"},"end":{"dateTime":"2026-12-10T10:00:00Z"}},
              {"status":"confirmed","attendees":[{"self":true,"responseStatus":"declined"}],"start":{"dateTime":"2026-12-10T09:00:00Z"},"end":{"dateTime":"2026-12-10T10:00:00Z"}},
              {"status":"tentative","attendees":[{"self":true,"responseStatus":"accepted"}],"start":{"dateTime":"2026-12-10T09:15:00Z"},"end":{"dateTime":"2026-12-10T09:45:00Z"}}
            ]}
            """));

        IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await new GoogleCalendarClient(new HttpClient(handler)).ListBusyPeriodsAsync("access-1", From, To, default);

        Assert.Equal((new DateTime(2026, 12, 10, 9, 15, 0), new DateTime(2026, 12, 10, 9, 45, 0)), Assert.Single(busy));
    }

    [Fact]
    public async Task ListBusyPeriodsAsync_ReadsAnAllDayEventInTheCalendarsZone()
    {
        ControlledHandler handler = new((HttpStatusCode.OK, """
            {"timeZone":"Africa/Lagos","items":[{"status":"confirmed","start":{"date":"2026-12-10"},"end":{"date":"2026-12-11"}}]}
            """));

        IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await new GoogleCalendarClient(new HttpClient(handler))
            .ListBusyPeriodsAsync("access-1", new DateTime(2026, 12, 9, 22, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 9, 23, 30, 0, DateTimeKind.Utc), default);

        // Lagos midnight is 23:00 UTC the day before.
        Assert.Equal((new DateTime(2026, 12, 9, 23, 0, 0), new DateTime(2026, 12, 9, 23, 30, 0)), Assert.Single(busy));
    }

    [Fact]
    public async Task ListBusyPeriodsAsync_FollowsEveryPage()
    {
        ControlledHandler handler = new(
            (HttpStatusCode.OK, """{"nextPageToken":"page-2","items":[]}"""),
            (HttpStatusCode.OK, """{"items":[{"status":"confirmed","start":{"dateTime":"2026-12-10T09:00:00Z"},"end":{"dateTime":"2026-12-10T09:30:00Z"}}]}"""));

        IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await new GoogleCalendarClient(new HttpClient(handler)).ListBusyPeriodsAsync("access-1", From, To, default);

        Assert.Single(busy);
        Assert.Contains("pageToken=page-2", handler.Requests[1].Url);
    }

    [Fact]
    public async Task ListBusyPeriodsAsync_WhenGoogleRefuses_SaysWhy()
    {
        ControlledHandler handler = new((HttpStatusCode.Forbidden, """{"error":{"errors":[{"reason":"insufficientPermissions"}]}}"""));

        GoogleCalendarException error = await Assert.ThrowsAsync<GoogleCalendarException>(() =>
            new GoogleCalendarClient(new HttpClient(handler)).ListBusyPeriodsAsync("access-1", From, To, default));

        Assert.Equal(GoogleCalendarFailure.AccessLost, error.Failure);
    }

    [Fact]
    public async Task RefreshAsync_ReturnsTheScopesGoogleGranted()
    {
        ControlledHandler handler = new((HttpStatusCode.OK, """{"access_token":"access-9","expires_in":3599,"scope":"openid https://www.googleapis.com/auth/calendar.events"}"""));
        GoogleOAuthClient client = new(new HttpClient(handler), Options.Create(new GoogleCalendarSettings { ClientId = "id", ClientSecret = "secret" }));

        GoogleAccessToken token = await client.RefreshAsync("refresh-1", default);

        Assert.Equal(["openid", "https://www.googleapis.com/auth/calendar.events"], token.Scopes);
    }

    [Theory]
    [InlineData("invalid_grant", true)]
    [InlineData("invalid_client", false)]
    public async Task RefreshAsync_WhenGoogleRefuses_TellsARevokedTokenApart(string code, bool revoked)
    {
        ControlledHandler handler = new((HttpStatusCode.BadRequest, $$"""{"error":"{{code}}"}"""));
        GoogleOAuthClient client = new(new HttpClient(handler), Options.Create(new GoogleCalendarSettings { ClientId = "id", ClientSecret = "secret" }));

        GoogleOAuthException error = await Assert.ThrowsAnyAsync<GoogleOAuthException>(() => client.RefreshAsync("refresh-1", default));

        Assert.Equal(revoked, error is GoogleAccessRevokedException);
        Assert.Contains("grant_type=refresh_token", handler.Requests[0].Body);
    }

    [Fact]
    public async Task RefreshAsync_ReturnsTheAccessTokenAndHowLongItLasts()
    {
        ControlledHandler handler = new((HttpStatusCode.OK, """{"access_token":"access-9","expires_in":3599}"""));
        GoogleOAuthClient client = new(new HttpClient(handler), Options.Create(new GoogleCalendarSettings { ClientId = "id", ClientSecret = "secret" }));

        GoogleAccessToken token = await client.RefreshAsync("refresh-1", default);

        Assert.Equal(("access-9", TimeSpan.FromSeconds(3599)), (token.Token, token.Lifetime));
    }

    private sealed class ControlledHandler(params (HttpStatusCode Status, string Body)[] replies) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Token, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.Parameter, body));
            (HttpStatusCode status, string reply) = replies[Math.Min(Requests.Count - 1, replies.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }
}
