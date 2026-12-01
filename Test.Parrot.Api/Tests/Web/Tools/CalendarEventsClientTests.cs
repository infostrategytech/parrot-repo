using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Components.Pages.Dashboard.Conversations;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.Tools;
using Parrot.Web.Services;

namespace Test.Parrot.Api.Tests.Web.Tools;

// Controlled contract responses only: what the inbox's event form sends, and how it reads the answers.
public sealed class CalendarEventsClientTests
{
    private static readonly Guid ConnectionId = Guid.Parse("6a1f4c1e-2b0d-4c9e-9a3e-0c2b7b9d1a10");

    [Fact]
    public async Task StatusAsync_ReadsWhetherEventsCanBeAdded()
    {
        (CalendarEventsClient client, ControlledHandler handler) = Client(new { status = "NeedsAttention" });

        Assert.Equal(CalendarStatus.NeedsAttention, await client.StatusAsync());
        Assert.Equal(("/api/calendar-events/status", "controlled-test-token"), (handler.Path, handler.Token));
    }

    [Fact]
    public async Task CreateAsync_SendsTheWallClockTimeAndZoneToTheConversationsRoute()
    {
        Guid requestId = Guid.NewGuid();
        (CalendarEventsClient client, ControlledHandler handler) = Client(new
        {
            id = requestId, title = "Appointment with Ada", startsAt = "2026-12-02T09:00:00Z", endsAt = "2026-12-02T10:00:00Z",
            timeZone = "Africa/Lagos", link = "https://www.google.com/calendar/event?eid=abc",
        });

        CalendarEvent added = await client.CreateAsync(ConnectionId, "+234 801",
            new NewCalendarEvent(requestId, "Appointment with Ada", new DateTime(2026, 12, 2, 10, 0, 0), 60, "Africa/Lagos", "Bring swatches"));

        Assert.Equal((HttpMethod.Post, $"/api/conversations/{ConnectionId}/calendar-events?sender=%2B234%20801"), (handler.Method, handler.Path));
        using JsonDocument body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("2026-12-02T10:00:00", body.RootElement.GetProperty("startsAt").GetString());
        Assert.Equal(("Africa/Lagos", 60), (body.RootElement.GetProperty("timeZone").GetString(), body.RootElement.GetProperty("durationMinutes").GetInt32()));
        Assert.Equal(requestId, body.RootElement.GetProperty("requestId").GetGuid());
        Assert.Equal("https://www.google.com/calendar/event?eid=abc", added.Link);
    }

    [Fact]
    public async Task CreateAsync_WhenTheApiRefuses_CarriesItsWordsForTheForm()
    {
        (CalendarEventsClient client, ControlledHandler handler) = Client(new
        {
            errorCode = "VALIDATION_ERROR", message = "Google Calendar needs reconnecting. The owner can reconnect it on the Tools page.",
        });
        handler.Status = HttpStatusCode.BadRequest;

        ApiException error = await Assert.ThrowsAsync<ApiException>(() =>
            client.CreateAsync(ConnectionId, "234801", new NewCalendarEvent(Guid.NewGuid(), "Visit", new DateTime(2026, 12, 2, 10, 0, 0), 30, "Africa/Lagos", null)));

        Assert.Equal("Google Calendar needs reconnecting. The owner can reconnect it on the Tools page.", error.UserMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Available_FollowsTheToolsSwitch(bool enabled) =>
        Assert.Equal(enabled, Client(new { }, enabled).Client.Available);

    [Theory]
    [InlineData(30, "30 minutes")]
    [InlineData(60, "1 hour")]
    [InlineData(90, "1 hour 30 minutes")]
    [InlineData(120, "2 hours")]
    public void DurationWords_ReadPlainly(int minutes, string words) => Assert.Equal(words, NewEventDialog.DurationWords(minutes));

    private static (CalendarEventsClient Client, ControlledHandler Handler) Client(object reply, bool enabled = true)
    {
        AuthState auth = new();
        auth.SetUser(new AuthResponse { Token = "controlled-test-token", UserId = "test-member", WorkspaceId = "test-workspace", ExpiresAt = DateTime.UtcNow.AddHours(1) });
        ControlledHandler handler = new(reply);
        return (new CalendarEventsClient(new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") }, auth, new ToolsOptions { Enabled = enabled }), handler);
    }

    private sealed class ControlledHandler(object reply) : HttpMessageHandler
    {
        public string? Path { get; private set; }

        public string? Body { get; private set; }

        public string? Token { get; private set; }

        public HttpMethod? Method { get; private set; }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.PathAndQuery;
            Method = request.Method;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Token = request.Headers.Authorization?.Parameter;
            return new HttpResponseMessage(Status) { Content = JsonContent.Create(reply) };
        }
    }
}
