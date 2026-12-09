using System.Net;
using System.Text;
using Parrot.Mobile.AppHost;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

// The real app's agents' day (designer, 6 December 2026): the web's AI Operations routes, owner only, loaded as asked.
static class MobileAiOperationsFeedChecks
{
    public static async Task RunAsync()
    {
        const string owner = """{"workspaceId":"test-workspace","role":"Owner","isCustomRole":false}""";
        Transport transport = new();
        using HttpClient http = new(transport) { BaseAddress = new("https://test.invalid") };
        MobileApiSession session = new(http);
        ApiMobileAiOperationsFeed feed = new(session);
        await session.KeepAsync(new() { Token = "owner-token", WorkspaceId = "test-workspace" });
        AiAgent tobi = new() { Id = "agt_tobi", Name = "Tobi" };

        transport.Respond = request => request.AbsolutePath switch
        {
            "/api/workspaces/current/access" => Json(owner),
            "/api/ai-operations/waiting" => Json("""[{"agentName":"Kora","customer":"Musa","question":"Is the strap gold?","agentId":"agt_kora","conversationId":"c1"}]"""),
            "/api/ai-operations/today" => Json(request.Query.Contains("agentId=agt_tobi")
                ? """{"conversations":5,"answeredAlone":4,"passedToTeam":1,"tasksCreated":1,"teamReplyMinutes":6}"""
                : """{"conversations":9,"answeredAlone":7,"passedToTeam":2,"tasksCreated":1}"""),
            "/api/ai-operations/week" => Json("[1,2,0,4,5,6,5]"),
            "/api/ai-operations/recent" => Json("""[{"customer":"Lebo","channel":"instagram","outcome":"Answered","task":null,"minutesAgo":12,"turnId":"t1","conversationKey":"k1"}]"""),
            var path => throw new Exception($"Unexpected route: {path}"),
        };

        Check(!feed.Available && feed.Today(tobi) == AgentToday.None, "Nothing shows before the owner's access is read.");
        await feed.RefreshAsync();
        Check(feed.Available && feed.Waiting([]).Single().AgentId == "agt_kora", "The owner sees the waiting questions once refreshed.");

        // An agent's day loads when a screen first asks, and says so.
        int changed = 0;
        feed.Changed += () => changed++;
        Check(feed.Today(tobi) == AgentToday.None, "A first ask starts the load and shows nothing made up.");
        await WaitAsync(() => changed > 0);
        Check(feed.Today(tobi) is { Conversations: 5, AnsweredAlone: 4, PassedToTeam: 1, TeamReplyMinutes: 6 }, "Tobi's day, as the API counts it.");
        Check(feed.Week(tobi).SequenceEqual([1, 2, 0, 4, 5, 6, 5]), "Seven days, oldest first.");
        Check(feed.Recent(tobi).Single() is { Customer: "Lebo", Outcome: ConversationOutcome.Answered, MinutesAgo: 12 }, "Recent conversations with their outcome.");
        Check(transport.Queries.Any(query => query.Contains("agentId=agt_tobi") && query.Contains("limit=20")), "Recent is asked for one agent, twenty at most.");

        // The workspace's day comes with the refresh (nothing shows as 0 before it's read): no agent filter, each reply counted once.
        Check(feed.WorkspaceToday() is { Conversations: 9, AnsweredAlone: 7 }, "The workspace's own figures, not agents added up.");

        // Anyone else: nothing workspace-wide.
        MobileApiSession other = new(http);
        ApiMobileAiOperationsFeed theirs = new(other);
        await other.KeepAsync(new() { Token = "member-token", WorkspaceId = "test-workspace" });
        transport.Respond = request => request.AbsolutePath == "/api/workspaces/current/access"
            ? Json("""{"workspaceId":"test-workspace","role":"Conversation Manager","isCustomRole":false}""")
            : throw new Exception("A teammate must not read workspace-wide figures.");
        await theirs.RefreshAsync();
        Check(!theirs.Available && theirs.OwnerOnly && theirs.Today(tobi) == AgentToday.None, "Only the owner sees the agents' day.");

        // Another workspace: nothing of the last one's.
        transport.Respond = request => request.AbsolutePath == "/api/workspaces/current/access"
            ? Json(owner.Replace("test-workspace", "next-workspace", StringComparison.Ordinal))
            : Json("[]");
        await session.KeepAsync(new() { Token = "owner-token-2", WorkspaceId = "next-workspace" });
        Check(!feed.Available && feed.Today(tobi) == AgentToday.None, "The last workspace's figures are not shown for the next.");
        Console.WriteLine("Mobile agents' day: owner only, loaded as asked, workspace figures and workspace changes passed.");
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (int attempt = 0; attempt < 100 && !done(); attempt++) await Task.Delay(10);
        Check(done(), "Expected the feed to finish loading.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Transport : HttpMessageHandler
    {
        public List<string> Queries { get; } = [];
        public Func<Uri, HttpResponseMessage> Respond { get; set; } = _ => throw new InvalidOperationException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization?.Scheme == "Bearer", "Expected a signed-in read.");
            Queries.Add(request.RequestUri!.Query);
            return Task.FromResult(Respond(request.RequestUri!));
        }
    }
}
