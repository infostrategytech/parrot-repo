using System.Net;
using System.Text;
using System.Text.Json;
using Parrot.Mobile.AppHost;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;

static class MobileAgentManagementChecks
{
    public static async Task RunAsync()
    {
        const string address = "/api/v1/agents";
        const string assignments = "/api/v1/channels";
        const string access = "/api/workspaces/current/access";
        const string target = address + "/agt_1";
        const string wa = "94cd5fff-7e55-4054-8fed-d55ea83d6233";
        var transport = new Transport();
        using var http = new HttpClient(transport) { BaseAddress = new("https://omni.test.invalid") };
        var session = new MobileApiSession(http);
        await session.KeepAsync(new() { Token = "management-test", WorkspaceId = "test-agent-workspace" });
        var store = new ApiMobileAgentDirectory(session, http);
        var ct = CancellationToken.None;
        var permit = true;
        var createAttempts = 0;
        string Agent(int version, string status = "draft", bool isLive = false, string name = "Kora", string tone = "warm") =>
            JsonSerializer.Serialize(new { agent_id = "agt_1", name, status, is_live = isLive,
                use_case = "support", avatar = "look-pip-violet", brief = "Answer questions.",
                settings = new { tone, can_place_orders = false }, version });
        transport.Respond = call => (call.Method, call.Path) switch
        {
            ("GET", access) => Json(permit
                ? """{"workspaceId":"test-agent-workspace","permissions":["agents.create","agents.edit"],"channels":[]}"""
                : """{"workspaceId":"test-agent-workspace","permissions":[],"channels":[]}"""),
            ("GET", address) => Json($$"""{"items":[{{Agent(5)}}],"next_cursor":null}"""),
            ("GET", assignments) => Json($$"""{"items":[{"connection_id":"{{wa}}","agent_id":"agt_1","platform":"whatsapp","enabled":true,"version":2},{"connection_id":"{{wa}}","agent_id":"agt_other","platform":"whatsapp","enabled":true,"version":3}],"next_cursor":null}"""),
            ("PATCH", target) when call.Version == "5" => Json(Agent(6, name: "Kora updated", tone: "professional")),
            ("PATCH", target + "/live") when call.Version == "6" => Json(Agent(7, "published", true, "Kora updated", "professional")),
            ("DELETE", $"/api/v1/channels/{wa}/agents/agt_1") when call.Version == "2" => new(HttpStatusCode.NoContent),
            ("POST", address) when ++createAttempts == 1 => new(HttpStatusCode.ServiceUnavailable),
            ("POST", address) => Json(Agent(1), HttpStatusCode.Created),
            _ => throw new Exception($"Unexpected agent request: {call.Method} {call.Path} v{call.Version}"),
        };

        var model = (await store.ListAsync(ct)).Single();
        Check(store.CanCreate && store.CanEdit && store.CanDelete(model) && store.ChannelsLoaded, "Expected fresh permission and draft controls.");
        model.Name = "Kora updated";
        model.Settings.Tone = AgentVoicePreset.Professional;
        await store.SaveAsync(model, ct);
        var update = transport.Calls.Single(call => call.Method == "PATCH");
        using (var payload = JsonDocument.Parse(update.Body!))
        {
            var data = payload.RootElement;
            Check(data.EnumerateObject().Count() == 2 && data.GetProperty("name").GetString() == "Kora updated" &&
                data.GetProperty("settings").EnumerateObject().Count() == 1 &&
                data.GetProperty("settings").GetProperty("tone").GetString() == "professional", "Send only the changes, not other settings.");
        }
        await store.SetLiveAsync(model.Id, true, ct);
        Check(!store.CanDelete(model), "A previously turned-on agent must not get the draft deletion action.");
        model.Channels.Single().IsEnabled = false;
        await store.SaveAsync(model, ct);
        Check(transport.Calls.Single(call => call.Method == "DELETE").Path.EndsWith("/agents/agt_1"), "Disable just this agent's link, not the provider or another agent.");

        permit = false;
        var requestCount = transport.Calls.Count(call => call.Method != "GET");
        try { await store.SetLiveAsync(model.Id, false, ct); throw new Exception("Expected denied write."); }
        catch (MobileAgentSaveException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { }
        Check(transport.Calls.Count(call => call.Method != "GET") == requestCount, "Check current permission before mutating.");

        permit = true;
        var newAgent = new AiAgent { Name = "Kora", IsDraft = true, IsActive = false, Settings = new() { UseCase = "support" } };
        try { await store.CreateAsync(newAgent, ct); throw new Exception("Expected an unconfirmed create."); }
        catch (MobileAgentSaveException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable) { }
        await store.CreateAsync(newAgent, ct);
        var creates = transport.Calls.Where(call => call.Method == "POST").ToList();
        Check(creates.Count == 2 && creates[0].Key?.Length == 32 && creates[0].Key == creates[1].Key,
            "Retry an unconfirmed draft with the same idempotency key.");
        Check(!creates[1].Body!.Contains("is_live") && !creates[1].Body!.Contains("can_access_products"),
            "Creation cannot turn on an agent or invent a catalog access field.");
        await session.KeepAsync(new() { Token = "other-session", WorkspaceId = "different-workspace" });
        Check(!store.CanEdit && !store.CanCreate, "Another workspace must never inherit agent management permissions.");
        Console.WriteLine("Mobile agent management: field deltas, revision checks, per-agent channel links, permission changes and draft retries passed.");
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed record Call(string Method, string Path, string? Version, string? Key, string? Body);
    private sealed class Transport : HttpMessageHandler
    {
        public List<Call> Calls { get; } = [];
        public Func<Call, HttpResponseMessage> Respond { get; set; } = _ => throw new InvalidOperationException();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Headers.Authorization?.Parameter == "management-test", "Only the bound workspace token may be used.");
            var call = new Call(request.Method.Method, request.RequestUri!.PathAndQuery,
                request.Headers.TryGetValues("If-Match", out var version) ? version.Single() : null,
                request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            lock (Calls) { Calls.Add(call); return Respond(call); }
        }
    }
}
