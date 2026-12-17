using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Parrot.Application.Notifications;
using Parrot.Domain.Entities;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;
using Parrot.Web.Services.Realtime;
using Xunit;

namespace Test.Parrot.Api.Tests.Web.Settings;

// The bell on the web, from the API: what it reads and how, that one read serves the bell, the page and the pop-ups
// until the API says something changed, and that the API's lines read as the bell's own.
public sealed class ApiNotificationFeedTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid Id = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private readonly Api _api = new();
    private readonly RealtimeClient _realtime;
    private readonly ApiNotificationFeed _feed;

    public ApiNotificationFeedTests()
    {
        AuthState auth = new();
        auth.SetUser(new AuthResponse { UserId = "me", WorkspaceId = "ws", Token = "token", ExpiresAt = DateTime.UtcNow.AddHours(1) });
        _realtime = new RealtimeClient(auth, new ConfigurationBuilder().Build(), NullLogger<RealtimeClient>.Instance);
        _feed = new ApiNotificationFeed(new HttpClient(_api) { BaseAddress = new Uri("http://api/") }, auth, _realtime);
    }

    private static UserNotification Kept() => new()
    {
        Id = Id, WorkspaceId = "ws", UserId = "me", Type = "TeamQuestionAsked", Group = "NeedsYou", Kind = "Action", Mark = "Team",
        Text = "A teammate asked you a question.", Detail = "Ada Obi asked about task T-12", Place = "Tasks", Href = "/dashboard/tasks/T-12",
        SubjectId = "q1", CreatedAt = new DateTime(2026, 12, 16, 9, 0, 0, DateTimeKind.Unspecified),
    };

    [Fact]
    public async Task It_reads_the_bell_as_the_API_sends_it()
    {
        _api.Reply(HttpStatusCode.OK, new[] { NotificationItems.From(Kept()) });

        AppNotification item = Assert.Single(await _feed.ReadAsync());

        Assert.Equal(("GET", "/api/notifications", "?take=100"), _api.Last);
        Assert.Equal(new AppNotification(Id.ToString(), AlertGroup.NeedsYou, NotificationKind.Action, NotificationMark.Team,
            "A teammate asked you a question.", "Tasks", new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero), true, "/dashboard/tasks/T-12",
            Type: NotificationType.TeamQuestionAsked, Detail: "Ada Obi asked about task T-12", SubjectId: "q1", WorkspaceId: "ws", RecipientId: "me"), item);
        Assert.True(item.NeedsYou);
    }

    [Fact]
    public async Task One_read_serves_everyone_until_the_API_says_it_changed()
    {
        _api.Reply(HttpStatusCode.OK, Array.Empty<NotificationItem>());
        int told = 0;
        _feed.Changed += () => told++;

        await _feed.ReadAsync();
        await _feed.ReadAsync();
        Assert.Equal(1, _api.Calls);

        await PushChangedAsync();
        Assert.Equal(1, told);
        await _feed.ReadAsync();
        Assert.Equal(2, _api.Calls);
    }

    [Fact]
    public async Task Marking_read_says_so_to_the_API_and_reads_again()
    {
        _api.Reply(HttpStatusCode.NoContent, null);
        int told = 0;
        _feed.Changed += () => told++;

        await _feed.MarkReadAsync(Id.ToString());
        Assert.Equal(("POST", $"/api/notifications/{Id}/read", ""), _api.Last);

        await _feed.MarkReadAsync(null);
        Assert.Equal(("POST", "/api/notifications/read-all", ""), _api.Last);
        Assert.Equal(2, told);
    }

    [Fact]
    public async Task One_that_is_gone_is_nothing_to_mark()
    {
        _api.Reply(HttpStatusCode.NotFound, new { message = "That notification isn't yours, or it's gone." });

        await _feed.MarkReadAsync(Id.ToString());
    }

    [Fact]
    public void A_name_this_app_does_not_know_yet_still_shows()
    {
        NotificationItem newer = NotificationItems.From(Kept()) with { Type = "SomethingNew", Group = "Elsewhere", Kind = "Other", Mark = "7", Resolution = "Later" };

        AppNotification item = NotificationApi.ToApp(newer);

        Assert.Equal((NotificationType.Legacy, AlertGroup.NeedsYou, NotificationKind.Update, NotificationMark.Problem, NotificationResolution.Completed),
            (item.Type, item.Group, item.Kind, item.Mark, item.Resolution));
    }

    [Fact]
    public void A_done_action_reads_as_done()
    {
        UserNotification kept = Kept();
        (kept.ReadAt, kept.ResolvedAt, kept.Resolution, kept.ResolvedNote) = (DateTime.UtcNow, DateTime.UtcNow, "Answered", "Bola answered");

        AppNotification item = NotificationApi.ToApp(NotificationItems.From(kept));

        Assert.False(item.Unread);
        Assert.False(item.NeedsYou);
        Assert.Equal((NotificationResolution.Answered, "Bola answered"), (item.Resolution, item.ResolvedNote));
    }

    // What the hub's "notificationsChanged" does, without a hub.
    private async Task PushChangedAsync()
    {
        Func<Task>? handler = (Func<Task>?)typeof(RealtimeClient)
            .GetField(nameof(RealtimeClient.NotificationsChanged), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_realtime);
        await handler!();
    }

    private sealed class Api : HttpMessageHandler
    {
        private HttpStatusCode _status = HttpStatusCode.OK;
        private string _body = "";

        public (string? Method, string? Path, string? Query) Last { get; private set; }
        public int Calls { get; private set; }

        public void Reply(HttpStatusCode status, object? body) => (_status, _body) = (status, body is null ? "" : JsonSerializer.Serialize(body, Json));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer token", request.Headers.Authorization?.ToString());
            Last = (request.Method.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query);
            Calls++;
            return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") });
        }
    }
}
