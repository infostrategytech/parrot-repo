using System.Net;
using System.Text;
using Parrot.Mobile.AppHost;

static class MobileAgentQuestionChecks
{
    public static async Task RunAsync()
    {
        const string accessPath = "/api/workspaces/current/access";
        const string waitingPath = "/api/ai-operations/waiting";
        const string connection = "91b31646-5825-48ae-bec6-8160db53baa3";
        const string permitted = """{"workspaceId":"questions-test","permissions":["conversations.view","conversations.take-over"]}""";
        const string rows = $$"""
            [{"agentId":"one","question":"Can you check the price?","approvalId":null,"conversationId":"{{connection}}:customer:one"},
             {"agentId":"one","question":"Repeated","approvalId":null,"conversationId":"{{connection}}:customer:one"},
             {"agentId":"two","question":"Can you check stock?","approvalId":null,"conversationId":"{{connection}}:customer-two"},
             {"agentId":"one","question":"Approve a discount","approvalId":"approval-1","conversationId":"{{connection}}:approval-only"},
             {"agentId":"one","question":"Missing link","approvalId":null,"conversationId":"missing"}]
            """;
        var handler = new Fake();
        using var client = new HttpClient(handler) { BaseAddress = new("https://qa.test.invalid/") };
        var session = new MobileApiSession(client);
        var provider = new ApiMobileAgentQuestions(session);
        var ct = CancellationToken.None;
        await session.KeepAsync(new() { Token = "questions-test-token", WorkspaceId = "questions-test" });
        handler.Read = path => Json(path == accessPath ? permitted : rows);
        var all = await provider.ReadAsync(null, ct);
        Check(all.Count == 2 && all[0].Key.ConnectionId == Guid.Parse(connection) && all[0].Key.Sender == "customer:one",
            "Use exact Inbox keys; exclude approvals, invalid targets and repeated conversations.");
        var agent = await provider.ReadAsync("two", ct);
        Check(agent is [{ AgentId: "two", Question: "Can you check stock?" }], "Agent detail should not show another agent’s question.");
        handler.Paths.Clear();
        handler.Read = _ => Json("""{"workspaceId":"questions-test","permissions":["conversations.view"]}""");
        Check((await provider.ReadAsync(null, ct)).Count == 0 && handler.Paths.SequenceEqual([accessPath]), "Only Inbox roles that can act on questions should fetch them.");
        handler.Read = path =>
        {
            if (path == accessPath) return Json(permitted);
            Check(path == waitingPath, "Unexpected waiting endpoint.");
            _ = session.KeepAsync(new() { Token = "other-session", WorkspaceId = "other-workspace" });
            return Json(rows);
        };
        Check((await provider.ReadAsync(null, ct)).Count == 0, "Do not show an open question from the previous workspace.");
        Console.WriteLine("Mobile agent questions: accessible question links, approvals excluded, agent filtering and workspace changes passed.");
    }

    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Fake : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public Func<string, HttpResponseMessage> Read { get; set; } = _ => throw new InvalidOperationException();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == "questions-test-token", "The card must not submit an answer or use another workspace’s session.");
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            return Task.FromResult(Read(path));
        }
    }
}
