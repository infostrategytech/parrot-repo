using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.Features.Inbox;

internal static class RealtimeChecks
{
    public static async Task RunAsync()
    {
        await VerifyHubAsync();
        await VerifyThreadAsync();
        await VerifyFallbackAsync();
        VerifyQueue();
        Console.WriteLine("Passed: SignalR authentication/routing, background and workspace changes, message/receipt/media refresh, deduplication, HTTP fallback and loaded Inbox rows.");
    }

    private static async Task VerifyHubAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSignalR();
        await using var server = builder.Build();
        server.Use(async (request, next) =>
        {
            var authorized = request.Request.Headers.Authorization.ToString() is "Bearer first-token" or "Bearer next-token"
                || request.Request.Query["access_token"].ToString() is "first-token" or "next-token";
            if (authorized) await next();
            else request.Response.StatusCode = StatusCodes.Status401Unauthorized;
        });
        server.MapHub<FixtureInboxHub>("/hubs/messaging");
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(server.Urls.Single()) };
        var session = new MobileApiSession(http);
        var host = new MobileHostState();
        await using var live = new MobileInboxRealtime(session, host);
        var signals = Channel.CreateUnbounded<MobileInboxSignal>();
        live.Signal += change => signals.Writer.TryWrite(change);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await session.KeepAsync(SignedIn("first", "first-token"));
        var welcome = await signals.Reader.ReadAsync(ct);
        Check(welcome is { Workspace: "first", Kind: MobileInboxSignalKind.Refresh } && live.Connected("first"), "The native client did not connect to the web's authenticated hub route.");
        var hub = server.Services.GetRequiredService<IHubContext<FixtureInboxHub>>();
        var connection = Guid.NewGuid();
        await hub.Clients.All.SendAsync("messagePersisted", new { connectionId = connection, workspaceId = "different", sender = "stranger" }, ct);
        await hub.Clients.All.SendAsync("messagePersisted", new { connectionId = connection, workspaceId = "first", outgoing = true, sender = "business", receiver = "customer" }, ct);
        var message = await signals.Reader.ReadAsync(ct);
        Check(message is { Sender: "customer", Kind: MobileInboxSignalKind.Message } && message.Connection == connection,
            "Only the active workspace and the actual customer should match a push.");

        host.SetForeground(false);
        Check(!live.Connected("first"), "The app should pause its foreground connection while backgrounded.");
        await hub.Clients.All.SendAsync("receiptsChanged", new { connectionId = connection, customer = "customer" }, ct);
        host.SetForeground(true);
        var resumed = await signals.Reader.ReadAsync(ct);
        Check(resumed is { Kind: MobileInboxSignalKind.Refresh, Workspace: "first" }, "Returning to the app should reconcile its history, not apply a background packet.");

        await session.KeepAsync(SignedIn("next", "next-token"));
        var switched = await signals.Reader.ReadAsync(ct);
        Check(switched is { Workspace: "next", Kind: MobileInboxSignalKind.Refresh } && !live.Connected("first"),
            "A workspace switch must reauthenticate and retire the old connection.");
        await hub.Clients.All.SendAsync("mediaChanged", new { connectionId = connection, customer = "customer", messageId = "media" }, ct);
        Check(await signals.Reader.ReadAsync(ct) is { Kind: MobileInboxSignalKind.Media, Workspace: "next" }, "Media invalidation did not reach the new subscription.");
        session.Clear();
        Check(!live.Connected("next"), "Signing out must drop the connection.");
    }

    private static async Task VerifyThreadAsync()
    {
        var fixture = new ThreadTransport();
        using var http = new HttpClient(fixture) { BaseAddress = new Uri("https://test.invalid/") };
        var session = new MobileApiSession(http);
        await session.KeepAsync(SignedIn("workspace", "fixture-token"));
        var signals = new FixtureSignals();
        var inbox = new ApiInboxData(session, realtime: signals);
        var key = new InboxConversationKey(fixture.Connection, "client");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4)); // Less than the HTTP fallback interval.
        var ct = timeout.Token;
        var initial = await inbox.ReadAsync("workspace", key, null, ct);
        Check(initial.Messages is [{ Id: "sent", Status: "sent" }], "Test baseline did not load.");
        await using var watch = inbox.WatchAsync("workspace", key, ct).GetAsyncEnumerator(ct);
        var receipt = watch.MoveNextAsync().AsTask();
        fixture.Receipt = "read";
        signals.Send(new("wrong-workspace", MobileInboxSignalKind.Receipts, key.ConnectionId, key.Sender));
        signals.Send(new("workspace", MobileInboxSignalKind.Receipts, key.ConnectionId, key.Sender));
        Check(await receipt && watch.Current is { Message: { Id: "sent", Status: "read" }, NewIncoming: false }, "Receipts should update the existing message, not create a new unread one.");

        var next = watch.MoveNextAsync().AsTask();
        fixture.Incoming = true;
        signals.Send(new("workspace", MobileInboxSignalKind.Message, key.ConnectionId, key.Sender));
        signals.Send(new("workspace", MobileInboxSignalKind.Message, key.ConnectionId, key.Sender));
        Check(await next && watch.Current is { Message: { Id: "received" }, NewIncoming: true }, "One persisted incoming message should arrive promptly.");

        var media = watch.MoveNextAsync().AsTask();
        fixture.Ready = true;
        signals.Send(new("workspace", MobileInboxSignalKind.Media, key.ConnectionId, key.Sender));
        Check(await media && watch.Current is { Message: { Id: "received", Attachments: [{ State: "ready" }] }, NewIncoming: false },
            "The same attachment count with a new media state must replace the bubble without marking it as a new message.");
    }

    private static void VerifyQueue()
    {
        var store = new InboxSession();
        InboxQueueItem Item(string name) => new(new(Guid.Empty, name), name, "whatsapp", "", DateTimeOffset.UtcNow);
        var old = Item("loaded earlier"); var pushedOut = Item("moved outside first page");
        store.ApplyPage("space", new([Item("first"), pushedOut, old], null), true);
        store.Queue("space").Search = "queued text";
        store.ApplyLiveHead("space", new([Item("new"), Item("first")], 2), 2);
        Check(store.Queue("space").Items.Count == 4 && store.Queue("space").Items.Contains(old)
            && store.Queue("space").Items.Contains(pushedOut) && store.Queue("space").Search == "queued text",
            "A live refresh discarded loaded pages or the current filter.");
    }

    private static async Task VerifyFallbackAsync()
    {
        var fixture = new ThreadTransport();
        using var http = new HttpClient(fixture) { BaseAddress = new Uri("https://test.invalid/") };
        var session = new MobileApiSession(http);
        await session.KeepAsync(SignedIn("workspace", "fixture-token"));
        var inbox = new ApiInboxData(session, realtime: new FixtureSignals { Online = false });
        var key = new InboxConversationKey(fixture.Connection, "client");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        await inbox.ReadAsync("workspace", key, null, ct);
        await using var watch = inbox.WatchAsync("workspace", key, ct).GetAsyncEnumerator(ct);
        var next = watch.MoveNextAsync().AsTask();
        await fixture.InitialCheck.Task.WaitAsync(ct);
        fixture.Incoming = true; // No push: the disconnected client must find it by re-reading the API.
        Check(await next && watch.Current is { Message.Id: "received", NewIncoming: true }, "The HTTP fallback missed a new message.");
    }

    private static MobileApiSessionData SignedIn(string workspace, string token) => new()
    {
        UserId = "person", WorkspaceId = workspace, Token = token, Role = "Owner", ExpiresAt = DateTime.UtcNow.AddMinutes(5),
    };
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class FixtureSignals : IMobileInboxRealtime
    {
        public bool Foreground => true;
        public bool Online { get; init; } = true;
        public bool Connected(string workspace) => Online;
        public event Action<MobileInboxSignal>? Signal;
        public event Action<string>? QueueChanged { add { } remove { } }
        public event Action<string>? TasksChanged { add { } remove { } }
        public void Send(MobileInboxSignal change) => Signal?.Invoke(change);
    }
    private sealed class ThreadTransport : HttpMessageHandler
    {
        private readonly DateTime _now = DateTime.UtcNow;
        public Guid Connection { get; } = Guid.NewGuid();
        public volatile string Receipt = "sent";
        public volatile bool Incoming;
        public volatile bool Ready;
        public TaskCompletionSource InitialCheck { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/api/conversations")
                return Reply(new[] { new { connectionId = Connection, sender = "client", name = "Client", channel = "whatsapp",
                    preview = "Latest", updatedAt = _now, replyWindowHours = 24, lastCustomerMessageAt = _now } });
            if (!request.RequestUri.AbsolutePath.EndsWith("/messages")) throw new Exception("Unexpected Inbox API request.");
            var messages = new List<object> { new { id = "sent", text = "Earlier", outgoing = true, status = Receipt, receivedAt = _now } };
            if (Incoming) messages.Add(new { id = "received", text = "File", outgoing = false, status = "read", receivedAt = _now.AddSeconds(1),
                attachments = new[] { new { kind = "image", status = Ready ? "ready" : "pending", url = Ready ? "https://test.invalid/media" : null } } });
            var result = Reply(new { messages });
            if (Interlocked.Increment(ref _reads) == 2) InitialCheck.TrySetResult();
            return result;
        }
        private static Task<HttpResponseMessage> Reply(object value) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(value) });
    }
}

public sealed class FixtureInboxHub : Hub
{
    public Task Heartbeat() => Task.CompletedTask;
}
