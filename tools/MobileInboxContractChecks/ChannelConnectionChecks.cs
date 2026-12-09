using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Parrot.Mobile.AppHost;
using Parrot.Web.Features.Dashboard.Channels.Models;

static class ChannelConnectionChecks
{
    public static async Task RunAsync()
    {
        var liveWa = Guid.NewGuid();
        var disabledWa = Guid.NewGuid();
        var incompleteWa = Guid.NewGuid();
        var unrelatedWa = Guid.NewGuid();
        var ig = Guid.NewGuid();
        var fb = Guid.NewGuid();
        var tt = Guid.NewGuid();
        var noChannels = false;
        var tiktokForbidden = false;
        var switchWhileLoading = false;
        MobileApiSession session = null!;

        using var transport = new FakeChannels(async path =>
        {
            switch (path)
            {
                case "/api/connections":
                    return Json(noChannels ? [] : new[]
                    {
                        new { id = liveWa, channel = "whatsapp" },
                        new { id = disabledWa, channel = "whatsapp" },
                        new { id = incompleteWa, channel = "whatsapp" },
                        new { id = ig, channel = "instagram" },
                        new { id = fb, channel = "facebook" },
                        new { id = tt, channel = "tiktok" },
                        new { id = liveWa, channel = "whatsapp" },
                    });
                case "/api/whatsapp/connections":
                    if (switchWhileLoading)
                        await session.KeepAsync(new() { Token = "workspace-b", WorkspaceId = "b" });
                    return Json(new object[]
                    {
                        new { id = liveWa, displayPhoneNumber = "+000123", setupStatus = "receiving-configured" },
                        new { id = disabledWa, name = "Old line", disabledAt = DateTimeOffset.UtcNow, setupStatus = "receiving-configured" },
                        new { id = incompleteWa, phoneNumberId = "opaque-reference", setupStatus = "draft" },
                        new { id = unrelatedWa, displayPhoneNumber = "Not in directory", setupStatus = "receiving-configured" },
                    });
                case "/api/tiktok/setup":
                    return tiktokForbidden ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { }) }
                        : Json(new { connectionId = tt, authorized = true, displayName = "Test shop", needsReauthorization = true });
                default:
                    throw new InvalidOperationException($"Unexpected Channels API request: {path}");
            }
        });
        using var http = new HttpClient(transport) { BaseAddress = new Uri("https://test.invalid/") };
        session = new(http);
        await session.KeepAsync(new() { Token = "workspace-a", WorkspaceId = "a" });
        var channels = new ApiMobileChannelConnections(session);
        Check(channels.Available && !channels.CanSetUp, "Live Channels exposed setup actions.");

        var list = await channels.ListAsync();
        Check(list.Count == 6 && list.All(row => row.ConnectionId != unrelatedWa), "Directory IDs weren't enforced or deduplicated.");
        Check(list.Single(row => row.ConnectionId == liveWa) is { Status: ChannelStatus.Connected, AccountName: "+000123" }, "WhatsApp account isn't confirmed.");
        Check(list.Single(row => row.ConnectionId == disabledWa).Status == ChannelStatus.Disconnected, "A disabled account did not show as disconnected.");
        Check(list.Single(row => row.ConnectionId == incompleteWa) is { Status: ChannelStatus.NotConnected, AccountName: null }, "Unfinished setup displayed an internal phone ID or the wrong state.");
        Check(list.Single(row => row.ConnectionId == tt) is { Status: ChannelStatus.NeedsAttention, AccountName: "Test shop" }, "TikTok reauthorization was not surfaced.");
        Check(list.Where(row => row.Id is ChannelId.Instagram or ChannelId.Facebook).All(row => row.Status == ChannelStatus.StatusUnavailable), "Meta status was guessed.");

        tiktokForbidden = true;
        Check((await channels.ListAsync()).Single(row => row.ConnectionId == tt) is { Status: ChannelStatus.StatusUnavailable, AccountName: null }, "A denied provider response was treated as an empty or confirmed connection.");
        transport.Paths.Clear();
        noChannels = true;
        Check((await channels.ListAsync()).Count == 0 && transport.Paths.SequenceEqual(["/api/connections"]), "An empty workspace opened provider setup.");

        foreach (var setup in new Func<Task>[]
        {
            () => channels.ConnectAsync(ChannelId.Whatsapp, ChannelPath.New),
            () => channels.CheckTestMessageAsync(ChannelId.Whatsapp),
            () => channels.ForgetSetupAsync(ChannelId.Whatsapp),
        })
        {
            try { await setup(); }
            catch (NotSupportedException) { continue; }
            throw new Exception("A live Channels setup path was enabled.");
        }
        Check(transport.Paths.Count == 1, "A blocked action made an API request.");

        noChannels = false;
        switchWhileLoading = true;
        try { await channels.ListAsync(); }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Passed: visible channel IDs, provider status, unavailable states, embedded setup gate and workspace switching.");
            await DisconnectChecksAsync();
            return;
        }
        throw new Exception("A response from the previous workspace was returned after switching.");
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class FakeChannels(Func<string, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Paths { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == "workspace-a", "Channels made a write or sent an unexpected session.");
            var path = request.RequestUri!.AbsolutePath;
            Paths.Enqueue(path);
            return answer(path);
        }
    }

    private static async Task DisconnectChecksAsync()
    {
        var wa = Guid.NewGuid();
        var tt = Guid.NewGuid();
        var otherWa = Guid.NewGuid();
        var historyTt = Guid.NewGuid();
        var fb = Guid.NewGuid();
        var ig = Guid.NewGuid();
        var remoteChanged = false;
        var workspaceChangesBeforeWrite = false;
        var ambiguousWrite = false;
        MobileApiSession session = null!;
        using var transport = new DisconnectTransport(async (method, path) =>
        {
            if (method == HttpMethod.Post)
            {
                Check(path == $"/api/whatsapp/connections/{wa:D}/disable" || path == "/api/tiktok/setup/disable",
                    "A write targeted the wrong channel or unsupported provider.");
                if (ambiguousWrite) throw new HttpRequestException("Connection closed during simulated write.");
                return new(HttpStatusCode.NoContent);
            }
            Check(method == HttpMethod.Get, "Unexpected HTTP method.");
            if (path == $"/api/whatsapp/connections/{wa:D}")
            {
                if (workspaceChangesBeforeWrite)
                    await session.KeepAsync(new() { WorkspaceId = "changed", Token = "workspace-b" });
                return Json(new { id = wa, setupStatus = "receiving-configured" });
            }
            return path switch
            {
                "/api/connections" => Json(new[]
                {
                    new { id = wa, channel = "whatsapp" }, new { id = otherWa, channel = "whatsapp" },
                    new { id = tt, channel = "tiktok" }, new { id = historyTt, channel = "tiktok" },
                    new { id = fb, channel = "facebook" }, new { id = ig, channel = "instagram" },
                }),
                "/api/whatsapp/connections" => Json(new object[]
                {
                    new { id = wa, setupStatus = "receiving-configured" },
                    new { id = otherWa, setupStatus = "receiving-configured", disabledAt = DateTimeOffset.UtcNow },
                }),
                "/api/tiktok/setup" => Json(new { connectionId = remoteChanged ? Guid.NewGuid() : tt, authorized = true }),
                _ => throw new InvalidOperationException($"Unexpected request: {path}"),
            };
        });
        using var http = new HttpClient(transport) { BaseAddress = new Uri("https://test.invalid/") };
        session = new(http);
        var store = new ApiMobileChannelConnections(session);
        Task SignIn(string role, params string[] permissions) =>
            session.KeepAsync(new() { WorkspaceId = "test-workspace", Token = "workspace-a", Role = role, Permissions = [.. permissions] });

        await SignIn("Member");
        var readOnly = (await store.ListAsync()).Single(row => row.ConnectionId == wa);
        Check(!store.CanDisconnect(readOnly), "A member without permission was offered the action.");
        await ExpectAsync<InvalidOperationException>(() => store.DisconnectAsync(readOnly));
        Check(transport.Posts.IsEmpty, "An unauthorized call posted a disconnect.");

        await SignIn("Owner");
        var items = await store.ListAsync();
        var whatsApp = items.Single(row => row.ConnectionId == wa);
        var tikTok = items.Single(row => row.ConnectionId == tt);
        Check(store.CanDisconnect(whatsApp) && store.CanDisconnect(tikTok), "Owner cannot disconnect eligible accounts.");
        Check(items.Where(item => item != whatsApp && item != tikTok).All(item => !store.CanDisconnect(item)), "Unknown or disabled accounts were offered disconnect.");
        await ExpectAsync<InvalidOperationException>(() => store.DisconnectAsync(whatsApp with { ConnectionId = otherWa }));

        await store.DisconnectAsync(whatsApp);
        Check(transport.Posts.SequenceEqual([$"/api/whatsapp/connections/{wa:D}/disable"]), "WhatsApp didn't use the exact connection ID.");
        await ExpectAsync<InvalidOperationException>(() => store.DisconnectAsync(whatsApp));
        await store.DisconnectAsync(tikTok);
        Check(transport.Posts.Count == 2 && transport.Posts.Last() == "/api/tiktok/setup/disable", "TikTok did not use the supported route.");

        await SignIn("Channel manager", "channels.disconnect");
        items = await store.ListAsync();
        tikTok = items.Single(row => row.ConnectionId == tt);
        whatsApp = items.Single(row => row.ConnectionId == wa);
        Check(store.CanDisconnect(whatsApp), "A granted role was denied the action.");
        remoteChanged = true;
        await ExpectAsync<HttpRequestException>(() => store.DisconnectAsync(tikTok));
        Check(transport.Posts.Count == 2, "A replacement TikTok account could be disabled without review.");

        remoteChanged = false;
        ambiguousWrite = true;
        await ExpectAsync<HttpRequestException>(() => store.DisconnectAsync(whatsApp));
        await ExpectAsync<InvalidOperationException>(() => store.DisconnectAsync(whatsApp));
        Check(transport.Posts.Count == 3, "An unconfirmed write was sent again without a fresh read.");

        items = await store.ListAsync();
        workspaceChangesBeforeWrite = true;
        await ExpectAsync<OperationCanceledException>(() => store.DisconnectAsync(items.Single(row => row.ConnectionId == wa)));
        Check(transport.Posts.Count == 3, "A workspace switch allowed a stale disconnect.");
        Console.WriteLine("Passed: permitted disconnect, exact account targeting, stale and replaced connections, embedded-only setup, and no automatic retry.");
    }

    private static async Task ExpectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private sealed class DisconnectTransport(Func<HttpMethod, string, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Posts { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Headers.Authorization?.Parameter == "workspace-a", "A stale operation used a new workspace token.");
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post) Posts.Enqueue(path);
            return answer(request.Method, path);
        }
    }
}
