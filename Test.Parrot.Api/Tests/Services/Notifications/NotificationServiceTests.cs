using Microsoft.Extensions.Logging.Abstractions;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Notifications;
using Parrot.Application.Tasks;
using Parrot.Domain.Entities;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;
using Test.Parrot.Api.Tests.Services.Auth;
using Xunit;

namespace Test.Parrot.Api.Tests.Services.Notifications;

// Sending a notification: it's kept for the bell once per person, their open pages are told, and the types that reach a
// phone are pushed to the phones signed in to that workspace. A question about a task is the first thing that sends one.
public class NotificationServiceTests
{
    private const string Ws = "ws-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeNotificationRepository store = new();
    private readonly FakeAuthSessionRepository sessions = new();
    private readonly FakePushSender push = new();
    private readonly FakeNotificationLive live = new();

    private NotificationService Service() => new(store, sessions, push, live, new FixedClock(Now), NullLogger<NotificationService>.Instance);

    private void Phone(string userId, string token, string workspaceId = Ws) => sessions.Sessions.Add(new AuthSession
    {
        UserId = userId, WorkspaceId = workspaceId, Client = "mobile", RefreshTokenHash = Guid.NewGuid().ToString("N"),
        CreatedAt = Now.UtcDateTime, LastUsedAt = Now.UtcDateTime, ExpiresAt = Now.UtcDateTime.AddDays(30), PushToken = token,
    });

    private static Notice Asked(string question = "q1", string? detail = "Ada Obi asked about task T-12") => new(Ws, NotificationType.TeamQuestionAsked,
        AlertGroup.NeedsYou, NotificationKind.Action, NotificationMark.Team, "Tasks", "/dashboard/tasks/T-12", detail, question, $"question-asked:{question}");

    [Fact]
    public async Task A_notification_is_kept_for_each_person_once_and_their_pages_are_told()
    {
        IReadOnlyList<string> told = await Service().NotifyAsync(Asked(), ["u1", "u2", "u1", " "]);

        Assert.Equal(["u1", "u2"], told);
        UserNotification kept = Assert.Single(store.Items, n => n.UserId == "u1");
        Assert.Equal(("TeamQuestionAsked", "NeedsYou", "Action", "Team"), (kept.Type, kept.Group, kept.Kind, kept.Mark));
        Assert.Equal("A teammate asked you a question.", kept.Text);
        Assert.Equal("Ada Obi asked about task T-12", kept.Detail);
        Assert.Equal(Now.UtcDateTime, kept.CreatedAt);
        (string workspace, IReadOnlyCollection<string> people) = Assert.Single(live.Calls);
        Assert.Equal(Ws, workspace);
        Assert.Equal(["u1", "u2"], people);
    }

    [Fact]
    public async Task The_same_event_twice_notifies_once()
    {
        await Service().NotifyAsync(Asked(), ["u1"]);
        IReadOnlyList<string> again = await Service().NotifyAsync(Asked(), ["u1"]);

        Assert.Empty(again);
        Assert.Single(store.Items);
        Assert.Single(live.Calls);
    }

    [Fact]
    public async Task What_needs_the_person_is_pushed_to_their_phones_in_that_workspace()
    {
        Phone("u1", "phone-a");
        Phone("u1", "phone-elsewhere", "ws-2");
        Phone("u2", "phone-b");

        await Service().NotifyAsync(Asked(), ["u1"]);

        (IReadOnlyList<string> tokens, PushPayload payload) = Assert.Single(push.Sent);
        Assert.Equal(["phone-a"], tokens);
        Assert.Equal(new PushPayload(PushChannel.NeedsYou, NotificationPush.GroupKey(NotificationType.TeamQuestionAsked),
            "A teammate asked you a question.", "/dashboard/tasks/T-12", 1, "Ada Obi asked about task T-12"), payload);
    }

    [Fact]
    public async Task Repeats_waiting_are_counted_on_the_push()
    {
        Phone("u1", "phone-a");
        await Service().NotifyAsync(Asked("q1"), ["u1"]);
        await Service().NotifyAsync(Asked("q2"), ["u1"]);

        Assert.Equal(2, push.Sent[^1].Payload.Count);
        Assert.Equal(NotificationPush.Headline(NotificationType.TeamQuestionAsked, 2), push.Sent[^1].Payload.Title);
    }

    [Fact]
    public async Task What_only_goes_to_the_bell_is_not_pushed()
    {
        Phone("u1", "phone-a");
        // An answer is a push only for those who turn Tasks up to Everything; the default is Important.
        await Service().NotifyAsync(Asked() with { Type = NotificationType.TeamQuestionAnswered, DedupeKey = null }, ["u1"]);

        Assert.Empty(push.Sent);
        Assert.Single(store.Items);
    }

    [Fact]
    public async Task Without_firebase_it_still_reaches_the_bell()
    {
        Phone("u1", "phone-a");
        push.On = false;

        await Service().NotifyAsync(Asked(), ["u1"]);

        Assert.Empty(push.Sent);
        Assert.Single(store.Items);
    }

    [Fact]
    public async Task A_phone_firebase_says_is_gone_stops_getting_push()
    {
        Phone("u1", "phone-a");
        push.Dead.Add("phone-a");

        await Service().NotifyAsync(Asked(), ["u1"]);

        Assert.Null(Assert.Single(sessions.Sessions).PushToken);
    }

    [Fact]
    public async Task A_push_that_fails_still_leaves_it_in_the_bell()
    {
        Phone("u1", "phone-a");
        push.Fail = true;

        Assert.Equal(["u1"], await Service().NotifyAsync(Asked(), ["u1"]));
        Assert.Single(store.Items);
    }

    [Fact]
    public async Task The_detail_is_one_short_line()
    {
        await Service().NotifyAsync(Asked(detail: "Ada\nasked   about\t" + new string('x', 400)), ["u1"]);

        string detail = Assert.Single(store.Items).Detail!;
        Assert.StartsWith("Ada asked about x", detail);
        Assert.Equal(UserNotificationLimits.Detail, detail.Length);
        Assert.EndsWith("…", detail);
    }

    [Fact]
    public async Task People_read_only_their_own_newest_first_and_mark_them_read()
    {
        NotificationService service = Service();
        await service.NotifyAsync(Asked("q1"), ["u1", "u2"]);
        store.Items[0].CreatedAt = Now.UtcDateTime.AddMinutes(-5);
        await service.NotifyAsync(Asked("q2"), ["u1"]);

        IReadOnlyList<NotificationItem> mine = await service.ListAsync("u1", Ws, null);
        Assert.Equal(["q2", "q1"], mine.Select(n => n.SubjectId));
        Assert.All(mine, n => Assert.Equal("u1", n.RecipientId));
        Assert.Equal(2, (await service.UnreadAsync("u1", Ws)).Unread);

        Assert.True(await service.MarkReadAsync("u1", Ws, mine[0].Id));
        Assert.True(await service.MarkReadAsync("u1", Ws, mine[0].Id)); // already read: still fine
        Assert.Equal(1, (await service.UnreadAsync("u1", Ws)).Unread);
        Assert.False(await service.MarkReadAsync("u2", Ws, mine[0].Id)); // not theirs

        await service.MarkReadAsync("u1", Ws, null);
        Assert.Equal(0, (await service.UnreadAsync("u1", Ws)).Unread);
        Assert.Equal(1, (await service.UnreadAsync("u2", Ws)).Unread);
        Assert.Empty(await service.ListAsync("u1", "ws-2", null));
    }

    [Fact]
    public async Task A_question_asked_reaches_the_person_asked()
    {
        RecordingQuestionNotifier screens = new();
        NotifyingTaskQuestionNotifier notifier = new(screens, Service(), NullLogger<NotifyingTaskQuestionNotifier>.Instance);
        Phone("bola", "phone-bola");
        Guid id = Guid.NewGuid();

        await notifier.ChangedAsync(Ws, null, Change(id, "asked", by: Ada), CancellationToken.None);

        UserNotification kept = Assert.Single(store.Items);
        Assert.Equal(("bola", "TeamQuestionAsked", "/dashboard/tasks/T-12", "Ada Obi asked about task T-12", id.ToString()),
            (kept.UserId, kept.Type, kept.Href, kept.Detail, kept.SubjectId));
        Assert.Single(push.Sent);
        Assert.Single(screens.Changes);
    }

    [Fact]
    public async Task An_answer_closes_the_question_and_tells_who_asked()
    {
        NotifyingTaskQuestionNotifier notifier = new(new RecordingQuestionNotifier(), Service(), NullLogger<NotifyingTaskQuestionNotifier>.Instance);
        Guid id = Guid.NewGuid();
        await notifier.ChangedAsync(Ws, null, Change(id, "asked", by: Ada), CancellationToken.None);

        await notifier.ChangedAsync(Ws, null, Change(id, "answered", by: Bola), CancellationToken.None);

        UserNotification asked = store.Items.Single(n => n.UserId == "bola");
        Assert.Equal((Now.UtcDateTime, "Answered"), (asked.ResolvedAt!.Value, asked.Resolution));
        UserNotification answered = store.Items.Single(n => n.UserId == "ada");
        Assert.Equal(("TeamQuestionAnswered", "Update", "Bola Ade answered about task T-12"), (answered.Type, answered.Kind, answered.Detail));
    }

    [Fact]
    public async Task A_question_closed_by_who_asked_is_withdrawn()
    {
        NotifyingTaskQuestionNotifier notifier = new(new RecordingQuestionNotifier(), Service(), NullLogger<NotifyingTaskQuestionNotifier>.Instance);
        Guid id = Guid.NewGuid();
        await notifier.ChangedAsync(Ws, null, Change(id, "asked", by: Ada), CancellationToken.None);

        await notifier.ChangedAsync(Ws, null, Change(id, "closed", by: Ada), CancellationToken.None);

        Assert.Equal("Withdrawn", Assert.Single(store.Items).Resolution);
    }

    [Fact]
    public async Task A_notification_that_cant_be_kept_never_stops_the_screens_being_told()
    {
        RecordingQuestionNotifier screens = new();
        store.Fail = true;
        NotifyingTaskQuestionNotifier notifier = new(screens, Service(), NullLogger<NotifyingTaskQuestionNotifier>.Instance);

        await notifier.ChangedAsync(Ws, null, Change(Guid.NewGuid(), "asked", by: Ada), CancellationToken.None);

        Assert.Single(screens.Changes);
    }

    [Fact]
    public void A_push_sent_reads_back_the_same()
    {
        PushPayload sent = new(PushChannel.UrgentTasks, "task-urgent", "3 tasks need your attention.", "/dashboard/tasks/T-1042", 3, "Blue bag for Ada");
        Assert.Equal(sent, NotificationPush.Read(NotificationPush.Data(sent)));

        PushPayload bare = new(PushChannel.Security, "sign-in", "New sign-in to your account.", null);
        Dictionary<string, string> data = NotificationPush.Data(bare);
        Assert.False(data.ContainsKey(PushPayloadKeys.Link));
        Assert.False(data.ContainsKey(PushPayloadKeys.Detail));
        Assert.Equal(bare, NotificationPush.Read(data));
    }

    private static readonly TaskPersonResponse Ada = new("ada", "Ada Obi");
    private static readonly TaskPersonResponse Bola = new("bola", "Bola Ade");

    private static TaskQuestionChangedEvent Change(Guid id, string change, TaskPersonResponse by) => new(id, 12, change, by, Ada, Bola);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingQuestionNotifier : ITaskQuestionNotifier
    {
        public List<TaskQuestionChangedEvent> Changes { get; } = [];

        public Task ChangedAsync(string workspaceId, Guid? connectionId, TaskQuestionChangedEvent change, CancellationToken ct)
        {
            Changes.Add(change);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_test_push_goes_to_my_phones_only_and_leaves_the_bell_alone()
    {
        Phone("u1", "tok-a");
        Phone("u1", "tok-b");
        Phone("u2", "tok-c");

        PushTestResult result = await Service().TestPushAsync("u1", Ws);

        Assert.Equal(("sent", null, 2, 0), (result.Status, result.Reason, result.Phones, result.Gone));
        (IReadOnlyList<string> tokens, PushPayload payload) = Assert.Single(push.Sent);
        Assert.Equal(["tok-a", "tok-b"], tokens.Order());
        Assert.Equal(NotificationService.TestHeadline, payload.Title);
        Assert.Equal(PushChannel.NeedsYou, payload.Channel);
        Assert.Empty(store.Items);
        Assert.Empty(live.Calls);
    }

    [Fact]
    public async Task A_test_push_says_why_it_was_not_sent()
    {
        push.On = false;
        Assert.Equal(("skipped", "no_firebase_key"), Outcome(await Service().TestPushAsync("u1", Ws)));

        push.On = true;
        Assert.Equal(("skipped", "no_phones"), Outcome(await Service().TestPushAsync("u1", Ws)));

        Phone("u1", "tok-a");
        push.Fail = true;
        Assert.Equal(("failed", "firebase_error"), Outcome(await Service().TestPushAsync("u1", Ws)));

        push.Fail = false;
        push.Dead.Add("tok-a");
        PushTestResult gone = await Service().TestPushAsync("u1", Ws);
        Assert.Equal(("failed", "phones_gone", 1), (gone.Status, gone.Reason, gone.Gone));
        Assert.Equal(("skipped", "no_phones"), Outcome(await Service().TestPushAsync("u1", Ws)));

        static (string, string?) Outcome(PushTestResult r) => (r.Status, r.Reason);
    }
}

/// <summary>The bell kept in memory, as EfNotificationRepository keeps it in the database.</summary>
public sealed class FakeNotificationRepository : INotificationRepository
{
    public List<UserNotification> Items { get; } = [];
    public bool Fail { get; set; }

    public Task<bool> AddAsync(UserNotification notification, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("database down");
        if (notification.DedupeKey is { } key && Items.Any(n => n.UserId == notification.UserId && n.DedupeKey == key)) return Task.FromResult(false);
        Items.Add(notification);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<UserNotification>> ListAsync(string userId, string workspaceId, int take, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<UserNotification>>([.. Items.Where(n => n.UserId == userId && n.WorkspaceId == workspaceId)
            .OrderByDescending(n => n.CreatedAt).Take(take)]);

    public Task<bool> ExistsAsync(string userId, string workspaceId, Guid id, CancellationToken ct = default) =>
        Task.FromResult(Items.Any(n => n.Id == id && n.UserId == userId && n.WorkspaceId == workspaceId));

    public Task<IReadOnlyList<UserNotification>> ListAboutAsync(string userId, string workspaceId, string subjectId, IReadOnlyCollection<string> types,
        DateTime since, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<UserNotification>>([.. Items.Where(n => n.UserId == userId && n.WorkspaceId == workspaceId && n.SubjectId == subjectId
            && types.Contains(n.Type) && n.CreatedAt >= since).OrderByDescending(n => n.CreatedAt)]);

    public Task<int> CountUnreadAsync(string userId, string workspaceId, string? type, CancellationToken ct = default) =>
        Task.FromResult(Items.Count(n => n.UserId == userId && n.WorkspaceId == workspaceId && n.ReadAt == null && n.ResolvedAt == null
            && (type == null || n.Type == type)));

    public Task<int> MarkReadAsync(string userId, string workspaceId, Guid? id, DateTime now, CancellationToken ct = default)
    {
        List<UserNotification> unread = [.. Items.Where(n => n.UserId == userId && n.WorkspaceId == workspaceId && n.ReadAt == null && (id == null || n.Id == id))];
        unread.ForEach(n => n.ReadAt = now);
        return Task.FromResult(unread.Count);
    }

    public Task<IReadOnlyList<string>> ResolveAsync(string workspaceId, string type, string subjectId, string resolution, string? note, DateTime now,
        CancellationToken ct = default)
    {
        List<UserNotification> open = [.. Items.Where(n => n.WorkspaceId == workspaceId && n.Type == type && n.SubjectId == subjectId && n.ResolvedAt == null)];
        open.ForEach(n => (n.ResolvedAt, n.Resolution, n.ResolvedNote) = (now, resolution, note));
        return Task.FromResult<IReadOnlyList<string>>([.. open.Select(n => n.UserId).Distinct()]);
    }
}

public sealed class FakePushSender : IPushSender
{
    public bool On { get; set; } = true;
    public bool Fail { get; set; }
    public HashSet<string> Dead { get; } = [];
    public List<(IReadOnlyList<string> Tokens, PushPayload Payload)> Sent { get; } = [];

    public bool Configured => On;

    public Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<string> tokens, PushPayload push, CancellationToken ct = default)
    {
        if (Fail) throw new HttpRequestException("firebase down");
        Sent.Add((tokens, push));
        return Task.FromResult<IReadOnlyList<string>>([.. tokens.Where(Dead.Contains)]);
    }
}

public sealed class FakeNotificationLive : INotificationLive
{
    public List<(string WorkspaceId, IReadOnlyCollection<string> UserIds)> Calls { get; } = [];

    public Task ChangedAsync(string workspaceId, IReadOnlyCollection<string> userIds, CancellationToken ct = default)
    {
        Calls.Add((workspaceId, [.. userIds]));
        return Task.CompletedTask;
    }
}
