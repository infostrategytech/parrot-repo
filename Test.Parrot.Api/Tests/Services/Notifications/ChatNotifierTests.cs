using Microsoft.Extensions.Logging.Abstractions;
using Parrot.Application.Messaging;
using Parrot.Application.Notifications;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Web.Features.Notifications;
using Test.Parrot.Api.Tests.Services.Auth;
using Test.Parrot.Api.Tests.Services.Teams;
using Test.Parrot.Api.Tests.Services.Workspaces;
using Xunit;

namespace Test.Parrot.Api.Tests.Services.Notifications;

// A customer's message into the bell: a new conversation for everyone who can read that chat (pushed), a further one
// as a new message (bell only by default), nothing more while it's unread, and never the message's words.
public class ChatNotifierTests
{
    private const string Ws = "ws-1";
    private const string Owner = "owner";
    private static readonly Guid WhatsApp = Guid.Parse("53d0a1b2-0000-0000-0000-000000000001");
    private static readonly Guid Instagram = Guid.Parse("53d0a1b2-0000-0000-0000-000000000002");

    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeWorkspaceRepository _workspaces = new();
    private readonly FakeTeamRepository _team = new();
    private readonly Access _access = new();
    private readonly FakeNotificationRepository _store = new();
    private readonly FakeAuthSessionRepository _sessions = new();
    private readonly FakePushSender _push = new();
    private readonly ChatNotifier _chats;
    private readonly Workspace _workspace;

    public ChatNotifierTests()
    {
        _workspace = _workspaces.Seed(Ws, Owner, "Ada's Cakes");
        NotificationService service = new(_store, _sessions, _push, new FakeNotificationLive(), _clock, NullLogger<NotificationService>.Instance);
        _chats = new ChatNotifier(_workspaces, _team, _access, _store, service, _clock);
        _sessions.Sessions.Add(new AuthSession
        {
            UserId = Owner, WorkspaceId = Ws, Client = "mobile", RefreshTokenHash = "h", CreatedAt = _clock.Now, LastUsedAt = _clock.Now,
            ExpiresAt = _clock.Now.AddDays(30), PushToken = "owner-phone",
        });
    }

    private StoredMessage Message(string id = "m1", bool outgoing = false, Guid? connection = null, string? name = "Grace Nwosu", TimeSpan? age = null) => new()
    {
        MessageId = id, ConversationKey = "k", Sequence = 1, Platform = MessagingPlatform.WhatsApp, ConnectionId = connection ?? WhatsApp,
        OwnerUserId = Ws, WorkspaceId = Ws, Outgoing = outgoing, Sender = "2348012345678", Receiver = "biz", SenderName = name,
        Type = "text", Text = "Do you deliver to Abuja?", PersistedAt = _clock.Now - (age ?? TimeSpan.Zero),
    };

    private void Teammate(string userId, bool canView, IReadOnlySet<Guid>? connections = null)
    {
        _team.Grants.Add(new WorkspaceGrant { OwnerId = Owner, UserId = userId, WorkspaceId = Ws, SystemRole = "agent" });
        _access.ByUser[userId] = new WorkspaceAccess(_workspace, "Agent",
            canView ? new HashSet<string> { WorkspacePermissions.ConversationsView } : new HashSet<string>(), new HashSet<string>(), connections);
    }

    [Fact]
    public async Task A_new_conversation_reaches_whoever_can_read_it_and_is_pushed()
    {
        Teammate("sola", canView: true);
        Teammate("analyst", canView: false);
        Teammate("ig-only", canView: true, connections: new HashSet<Guid> { Instagram });

        IReadOnlyList<string> told = await _chats.NotifyAsync(Message());

        Assert.Equal([Owner, "sola"], told);
        UserNotification kept = _store.Items.First(n => n.UserId == Owner);
        Assert.Equal(("ChatStarted", "Chats", "Inbox", $"/dashboard/inbox/{WhatsApp}:2348012345678", "Grace Nwosu on WhatsApp"),
            (kept.Type, kept.Group, kept.Place, kept.Href, kept.Detail));
        Assert.DoesNotContain(_store.Items, n => (n.Text + n.Detail).Contains("Abuja"));
        (IReadOnlyList<string> tokens, PushPayload payload) = Assert.Single(_push.Sent);
        Assert.Equal(["owner-phone"], tokens);
        Assert.Equal((PushChannel.Chats, "A customer started a conversation."), (payload.Channel, payload.Title));
    }

    [Fact]
    public async Task More_messages_while_it_is_unread_add_nothing()
    {
        await _chats.NotifyAsync(Message("m1"));

        Assert.Empty(await _chats.NotifyAsync(Message("m2")));
        Assert.Single(_store.Items);
    }

    [Fact]
    public async Task Once_read_a_further_message_is_a_new_message_in_the_bell_only()
    {
        await _chats.NotifyAsync(Message("m1"));
        _store.Items.ForEach(n => n.ReadAt = _clock.Now);
        _clock.Advance(TimeSpan.FromMinutes(30));

        await _chats.NotifyAsync(Message("m2"));

        Assert.Equal("ChatMessage", _store.Items[^1].Type);
        Assert.Single(_push.Sent);
    }

    [Fact]
    public async Task After_a_quiet_spell_it_is_a_new_conversation_again()
    {
        await _chats.NotifyAsync(Message("m1"));
        _store.Items.ForEach(n => n.ReadAt = _clock.Now);
        _clock.Advance(ChatNotifier.ConversationGap + TimeSpan.FromMinutes(1));

        await _chats.NotifyAsync(Message("m2"));

        Assert.Equal("ChatStarted", _store.Items[^1].Type);
        Assert.Equal(2, _push.Sent.Count);
    }

    [Fact]
    public async Task The_same_message_twice_notifies_once()
    {
        await _chats.NotifyAsync(Message("m1"));
        _store.Items.ForEach(n => n.ReadAt = _clock.Now);

        Assert.Empty(await _chats.NotifyAsync(Message("m1")));
        Assert.Single(_store.Items);
    }

    [Fact]
    public async Task Replies_old_messages_and_unknown_workspaces_say_nothing()
    {
        Assert.Empty(await _chats.NotifyAsync(Message(outgoing: true)));
        Assert.Empty(await _chats.NotifyAsync(Message(age: ChatNotifier.TooOld + TimeSpan.FromMinutes(1))));
        Assert.Empty(await _chats.NotifyAsync(Message() with { WorkspaceId = "elsewhere", OwnerUserId = "elsewhere" }));
        Assert.Empty(_store.Items);
    }

    [Fact]
    public async Task A_customer_without_a_name_is_a_customer()
    {
        await _chats.NotifyAsync(Message(name: null));

        Assert.Equal("A customer on WhatsApp", Assert.Single(_store.Items).Detail);
    }

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public DateTime Now => _now.UtcDateTime;
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Access : IWorkspaceAccessService
    {
        public Dictionary<string, WorkspaceAccess> ByUser { get; } = [];
        public Task<WorkspaceAccess?> GetAsync(string userId, string workspaceId) => Task.FromResult(ByUser.GetValueOrDefault(userId));
        public Task ForgetAsync(string ownerId, string userId) => Task.CompletedTask;
        public void Forget(string workspaceId, string userId) { }
    }
}
