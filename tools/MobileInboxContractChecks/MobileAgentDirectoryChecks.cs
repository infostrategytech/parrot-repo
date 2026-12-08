using System.Net;
using System.Text;
using Parrot.Mobile.AppHost;
using Parrot.Web.Features.Dashboard.AiAgents;

static class MobileAgentDirectoryChecks
{
    public static async Task RunAsync()
    {
        const string agents = "/api/v1/agents";
        const string channels = "/api/v1/channels";
        const string first = """{"items":[{"agent_id":"agt_1","name":"Mira","status":"published","is_live":true,"use_case":"support","avatar":"look-pip-violet"}],"next_cursor":"next/+?="}""";
        const string second = """{"items":[{"agent_id":"agt_2","name":"Bola","status":"draft","is_live":false,"use_case":"custom","role":"Returns guide"},{"agent_id":"agt_3","name":"Fila","status":"published","is_live":false,"use_case":"tracking"}],"next_cursor":null}""";
        const string linked = """{"items":[{"agent_id":"agt_1","platform":"whatsapp","enabled":true},{"agent_id":"agt_2","platform":"WHATSAPP","enabled":true},{"agent_id":"agt_1","platform":"WhatsApp","enabled":true},{"agent_id":"agt_1","platform":"tiktok","enabled":true},{"agent_id":"agt_1","platform":"instagram","enabled":false}],"next_cursor":null}""";
        var transport = new Transport();
        using var http = new HttpClient(transport) { BaseAddress = new("https://omni.test.invalid") };
        var session = new MobileApiSession(http);
        var reader = new ApiMobileAgentDirectory(session, http);
        var ct = CancellationToken.None;
        var result = await reader.ReadAsync(ct);
        Check(result.Status == MobileAgentDirectoryStatus.SignInRequired && transport.Paths.Count == 0, "Signed-out state must not call Omni.");
        await session.KeepAsync(new() { Token = "same-workspace-session", WorkspaceId = "qa-workspace" });
        transport.Respond = path => path switch
        {
            agents => Json(first),
            agents + "?cursor=next%2F%2B%3F%3D" => Json(second),
            channels => Json(linked),
            _ => throw new Exception($"Unexpected directory request: {path}"),
        };
        result = await reader.ReadAsync(ct);
        Check(result is { Status: MobileAgentDirectoryStatus.Loaded, ChannelsLoaded: true } && result.Agents.Count == 3 &&
            transport.Paths.Count == 3, "Expected the web's two directory pages and channel assignments.");
        Check(result.Agents.Select(AgentStates.Of).SequenceEqual([AgentState.Live, AgentState.Draft, AgentState.Off]) &&
            AgentStates.JobName(result.Agents[0]) == "Customer support" && AgentStates.JobName(result.Agents[1]) == "Returns guide" &&
            result.Agents[0].Mascot == "look-pip-violet", "Expected saved statuses, jobs and avatar.");
        Check(AgentStates.Channels(result.Agents[0]).SequenceEqual(["whatsapp", "tiktok"]) &&
            AgentStates.Channels(result.Agents[1]).SequenceEqual(["whatsapp"]) &&
            AgentStates.Channels(result.Agents[2]).Count == 0, "Keep assignment per agent, including overlapping assignments and TikTok; no duplicates or disabled links.");

        transport.Reset(path => path == agents ? Json(second) : new(HttpStatusCode.ServiceUnavailable));
        result = await reader.ReadAsync(ct);
        Check(result is { Status: MobileAgentDirectoryStatus.Loaded, ChannelsLoaded: false } && result.Agents.Count == 2,
            "Channel failure should not hide agents or be reported as a confirmed empty channel list.");
        transport.Reset(_ => Json("""{"items":[],"next_cursor":null}"""));
        result = await reader.ReadAsync(ct);
        Check(result is { Status: MobileAgentDirectoryStatus.Loaded, ChannelsLoaded: true } && result.Agents.Count == 0 &&
            // Channels are read alongside the agents (7 December 2026), so they may be asked for too.
            transport.Paths.Contains(agents), "Only a real empty result is treated as an empty workspace.");
        transport.Reset(_ => Json("""{"next_cursor":null}"""));
        Check((await reader.ReadAsync(ct)).Status == MobileAgentDirectoryStatus.Unavailable, "Missing items must not become zero agents.");
        transport.Reset(_ => Json(first));
        Check((await reader.ReadAsync(ct)).Status == MobileAgentDirectoryStatus.Unavailable && transport.Paths.Count(path => !path.Contains("channels", StringComparison.Ordinal)) == 2,
            "A repeating cursor must not loop or return a partial directory.");
        transport.Reset(_ => new(HttpStatusCode.Unauthorized));
        result = await reader.ReadAsync(ct);
        Check(result.Status == MobileAgentDirectoryStatus.SignInRequired && session.Current is not null,
            "Omni's 401 must not clear the main app sign-in.");
        transport.Reset(_ => new(HttpStatusCode.Forbidden));
        Check((await reader.ReadAsync(ct)).Status == MobileAgentDirectoryStatus.Forbidden, "Distinguish permission errors.");
        transport.Reset(path =>
        {
            _ = session.KeepAsync(new() { Token = "workspace-changed", WorkspaceId = "other" });
            return Json(second);
        });
        try
        {
            await reader.ReadAsync(ct);
            throw new Exception("The previous workspace's directory wasn't discarded.");
        }
        catch (OperationCanceledException) { }
        // The channel read starts with the agents (7 December 2026); nothing more is asked once the workspace changed.
        Check(transport.Paths.Count(path => !path.Contains("channels", StringComparison.Ordinal)) <= 1 && transport.Paths.Count(path => path.Contains("channels", StringComparison.Ordinal)) <= 1,
            "A workspace switch must not fetch more pages or assignments using the old session.");
        Console.WriteLine("Mobile agent directory: authenticated reads, paging, statuses, channels and workspace boundaries passed.");
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class Transport : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public Func<string, HttpResponseMessage> Respond { get; set; } = _ => throw new InvalidOperationException();

        public void Reset(Func<string, HttpResponseMessage> respond)
        {
            Paths.Clear();
            Respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == "same-workspace-session",
                "Omni directory must only send GET and use the current yára token.");
            var path = request.RequestUri!.PathAndQuery;
            Paths.Add(path);
            return Task.FromResult(Respond(path));
        }
    }
}
