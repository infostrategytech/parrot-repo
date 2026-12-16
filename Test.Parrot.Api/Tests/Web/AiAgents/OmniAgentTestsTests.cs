using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.AiAgents;
using Parrot.Web.Services;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// "Test as a customer" for one agent: the message goes through Parrot's API, and the agent's reply is read back from
// the AI service's session history until it comes.
public sealed class OmniAgentTestsTests
{
    private const string Agent = "agt_tobi";
    private const string Session = "s1";
    private const string Sent = "demo:agent:abc";
    private const string HistoryPath = "api/v1/agents/agt_tobi/test/sessions/s1/messages";

    [Fact]
    public async Task SendAsync_SendsThroughTheApiAndReturnsTheAgentsReplyOnceItComes()
    {
        Fixture f = new();
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", $$"""{"messageId":"{{Sent}}","sessionId":"s1","sentAt":"2026-12-16T09:00:00Z"}""", HttpStatusCode.Accepted);
        f.Omni.Answer("GET", HistoryPath, History(Owner(Sent)));
        f.Omni.Answer("GET", HistoryPath, History(Owner(Sent), Ai("demo:omni_1", "Your order ORD-1041 left Ikeja this morning.", "answered",
            tools: """["orders.lookup"]""", knowledge: """[{"item_id":"kn_1","text":"Lagos deliveries take one working day."}]""")));

        AgentTestReply reply = await f.Tests.SendAsync(Agent, Session, "Where is my order ORD-1041?");

        Seen post = Assert.Single(f.Api.Seen);
        Assert.Equal("Bearer session-token", post.Authorization);
        using JsonDocument body = JsonDocument.Parse(post.Body!);
        Assert.Equal("s1", body.RootElement.GetProperty("sessionId").GetString());
        Assert.Equal("Where is my order ORD-1041?", body.RootElement.GetProperty("text").GetString());
        Assert.Equal(2, f.Omni.Seen.Count);
        Assert.Equal("Bearer session-token", f.Omni.Seen[0].Authorization);
        Assert.Equal("Your order ORD-1041 left Ikeja this morning.", reply.Text);
        Assert.Equal(AgentTestOutcome.Answered, reply.Outcome);
        Assert.Equal(["orders.lookup"], reply.Tools);
        Assert.Equal([new AgentTestKnowledge("kn_1", "Lagos deliveries take one working day.")], reply.KnowledgeUsed);
        Assert.Null(reply.Escalation);
    }

    // The session's earlier replies answer earlier messages, not this one.
    [Fact]
    public async Task SendAsync_InASessionWithEarlierReplies_ReturnsTheReplyToThisMessage()
    {
        Fixture f = new();
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", $$"""{"messageId":"{{Sent}}"}""", HttpStatusCode.Accepted);
        f.Omni.Answer("GET", HistoryPath, History(Owner("demo:agent:first"), Ai("demo:omni_0", "Hello!", "answered"), Owner(Sent)));
        f.Omni.Answer("GET", HistoryPath, History(Owner("demo:agent:first"), Ai("demo:omni_0", "Hello!", "answered"), Owner(Sent),
            Ai("demo:omni_1", "We deliver across Lagos.", "answered")));

        AgentTestReply reply = await f.Tests.SendAsync(Agent, Session, "Do you deliver?");

        Assert.Equal("We deliver across Lagos.", reply.Text);
    }

    [Fact]
    public async Task SendAsync_WhenTheHistorySaysWhatAReplyAnswers_UsesThat()
    {
        Fixture f = new();
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", $$"""{"messageId":"{{Sent}}"}""", HttpStatusCode.Accepted);
        f.Omni.Answer("GET", HistoryPath, History(Ai("demo:omni_1", "Yes, we do.", "answered", inReplyTo: Sent), Owner(Sent)));

        AgentTestReply reply = await f.Tests.SendAsync(Agent, Session, "Do you deliver?");

        Assert.Equal("Yes, we do.", reply.Text);
    }

    [Fact]
    public async Task SendAsync_WhenTheAgentWouldHandOver_SaysWhy()
    {
        Fixture f = new();
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", $$"""{"messageId":"{{Sent}}"}""", HttpStatusCode.Accepted);
        f.Omni.Answer("GET", HistoryPath, History(Owner(Sent), Ai("demo:omni_1", "I'll pass this on. (With a real customer, this would go to your team.)", "escalated",
            escalation: """{"reason":"refund","summary":"The customer wants a refund.","priority":"normal"}""")));

        AgentTestReply reply = await f.Tests.SendAsync(Agent, Session, "I want a refund");

        Assert.Equal(AgentTestOutcome.Escalated, reply.Outcome);
        Assert.Equal(new AgentTestEscalation("refund", "The customer wants a refund."), reply.Escalation);
    }

    [Fact]
    public async Task SendAsync_WhenTheAgentCouldNotAnswer_SaysSo()
    {
        Fixture f = new();
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", $$"""{"messageId":"{{Sent}}"}""", HttpStatusCode.Accepted);
        f.Omni.Answer("GET", HistoryPath, History(Owner(Sent), Ai("demo:omni_1", "I couldn't answer that just now. Try again.", "no_answer")));

        AgentTestReply reply = await f.Tests.SendAsync(Agent, Session, "Hi");

        Assert.Equal(AgentTestOutcome.NoAnswer, reply.Outcome);
        Assert.Empty(reply.KnowledgeUsed);
    }

    [Fact]
    public async Task SendAsync_WhenNoReplyComesInTime_GivesUp()
    {
        Fixture f = new(giveUpAfter: TimeSpan.FromMilliseconds(50));
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", $$"""{"messageId":"{{Sent}}"}""", HttpStatusCode.Accepted);
        f.Omni.Answer("GET", HistoryPath, History(Owner(Sent)));

        await Assert.ThrowsAsync<TimeoutException>(() => f.Tests.SendAsync(Agent, Session, "Hi"));
    }

    [Fact]
    public async Task SendAsync_WhenTheSessionIsTooLongToFindTheReplyIn_SaysTheChatIsFull()
    {
        Fixture f = new();
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", $$"""{"messageId":"{{Sent}}"}""", HttpStatusCode.Accepted);
        f.Omni.Answer("GET", HistoryPath, History(Enumerable.Range(0, OmniAgentTests.HistoryLimit).Select(n => Owner($"demo:agent:{n}")).ToArray()));

        await Assert.ThrowsAsync<AgentTestSessionFullException>(() => f.Tests.SendAsync(Agent, Session, "Hi"));
    }

    // Another workspace's agent, or one deleted since: the API says not found, and nothing is waited for.
    [Fact]
    public async Task SendAsync_WhenTheApiFindsNoSuchAgent_ThrowsWithoutWaiting()
    {
        Fixture f = new();
        f.Api.Answer("POST", "api/agents/agt_tobi/test/messages", """{"errorCode":"NOT_FOUND","message":"Agent not found."}""", HttpStatusCode.NotFound);

        ApiException error = await Assert.ThrowsAsync<ApiException>(() => f.Tests.SendAsync(Agent, Session, "Hi"));

        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Empty(f.Omni.Seen);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Enabled_IsOnOnlyWhenTheSwitchSaysTrue(string? value, bool enabled)
    {
        Assert.Equal(enabled, new Fixture(agentTestSwitch: value).Tests.Enabled);
    }

    [Fact]
    public void NewSessionId_IsOneTheAiServiceAccepts()
    {
        Assert.Matches("^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$", OmniAgentTests.NewSessionId());
        Assert.NotEqual(OmniAgentTests.NewSessionId(), OmniAgentTests.NewSessionId());
    }

    private static string History(params string[] items) => $$"""{"items":[{{string.Join(",", items)}}]}""";

    private static string Owner(string id) =>
        $$"""{"message_id":"{{id}}","role":"owner","text":"Hi","outcome":null,"tools":[],"knowledge_used":[],"escalation":null,"trace_id":null,"created_at":"2026-12-16T09:00:00Z"}""";

    private static string Ai(string id, string text, string outcome, string tools = "[]", string knowledge = "[]", string escalation = "null", string? inReplyTo = null) =>
        $$"""{"message_id":"{{id}}","role":"ai","text":{{JsonSerializer.Serialize(text)}},"outcome":"{{outcome}}","tools":{{tools}},"knowledge_used":{{knowledge}},"escalation":{{escalation}},"trace_id":"t1","created_at":"2026-12-16T09:00:04Z"{{(inReplyTo is null ? "" : $",\"in_reply_to\":\"{inReplyTo}\"")}}}""";

    public sealed record Seen(string Method, string Path, string? Body, string? Authorization);

    /// <summary>Answers each request on a route with the next answer set for it, the last one again once they run out.</summary>
    public sealed class Answers : HttpMessageHandler
    {
        private readonly Dictionary<(string, string), Queue<(string Body, HttpStatusCode Status)>> _answers = [];

        public List<Seen> Seen { get; } = [];

        public void Answer(string method, string path, string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            if (!_answers.TryGetValue((method, path), out Queue<(string, HttpStatusCode)>? queue)) _answers[(method, path)] = queue = new();
            queue.Enqueue((body, status));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath.TrimStart('/');
            string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add(new(request.Method.Method, path, body, request.Headers.Authorization?.ToString()));
            if (!_answers.TryGetValue((request.Method.Method, path), out Queue<(string Body, HttpStatusCode Status)>? queue) || queue.Count == 0)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            (string answer, HttpStatusCode status) = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Fixture
    {
        public Answers Api { get; } = new();
        public Answers Omni { get; } = new();
        public OmniAgentTests Tests { get; }

        public Fixture(TimeSpan? giveUpAfter = null, string? agentTestSwitch = "true")
        {
            AuthState auth = new();
            auth.SetUser(new AuthResponse { Token = "session-token", ExpiresAt = DateTime.UtcNow.AddHours(1) });
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["OmniAi:AgentTest"] = agentTestSwitch })
                .Build();
            Tests = new OmniAgentTests(
                new HttpClient(Api) { BaseAddress = new Uri("http://parrot.test/") },
                new OmniAiClient(new HttpClient(Omni) { BaseAddress = new Uri("http://omni.test/") }, auth),
                configuration)
            {
                PollEvery = TimeSpan.FromMilliseconds(1),
                GiveUpAfter = giveUpAfter ?? TimeSpan.FromSeconds(5),
            };
        }
    }
}
