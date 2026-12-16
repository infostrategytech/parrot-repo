using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Test as a customer on the real app, as the web's (Omni handover, 11 December 2026): the message goes through
/// Parrot's API, which checks the agent is the workspace's and hands it to the AI service's test session for that
/// agent, so no customer sees it; the agent's reply is read back from the session's history until it comes. Each test
/// is its own session (a new one when the chat starts again). The rest of the briefing stays the basic one; the job is
/// told through the AI service's own conversation (orientation).
/// </summary>
public sealed class ApiMobileAgentBriefing(MobileApiSession api) : BasicAgentBriefing
{
    private static readonly HttpClient Omni = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://api.omni.irechargetech.com/"),
        Timeout = TimeSpan.FromSeconds(20),
    };

    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(60);

    // The test session for each agent; a chat starting again (one message so far) starts a new one.
    private readonly Dictionary<string, string> _sessions = new(StringComparer.Ordinal);

    public override bool CanTry => MobileBackend.Address == new Uri(MobileBackend.DefaultUrl) && api.Current is not null;

    /// <summary>
    /// Throws HttpRequestException with the API's status when it refuses the message (404 for an agent not found, 429
    /// for too many, 400 with its message), TimeoutException when no reply came in time, and
    /// <see cref="AgentTestSessionFullException"/> when the session is too long to find it in.
    /// </summary>
    public override async Task<AgentTryReply> TryAsync(AgentTryRequest request, CancellationToken cancellationToken = default)
    {
        MobileApiSessionData session = api.Current ?? throw new InvalidOperationException("Sign in to test your agent.");
        string agentId = request.AgentId ?? throw new InvalidOperationException("Open the agent again to test it.");
        if (request.History.Count(turn => turn.FromCustomer) <= 1 || !_sessions.TryGetValue(agentId, out string? sessionId))
            _sessions[agentId] = sessionId = AgentTestReplies.NewSessionId();

        string messageId = await SendAsync(session, agentId, sessionId, request.Message, cancellationToken);
        string path = AgentTestReplies.HistoryPath(agentId, sessionId);
        AgentTestReply reply = await AgentTestReplies.WaitForReplyAsync(token => ReadHistoryAsync(path, token), messageId, PollEvery, GiveUpAfter, cancellationToken);
        return AgentTestReplies.ToTryReply(reply);
    }

    private async Task<string> SendAsync(MobileApiSessionData session, string agentId, string sessionId, string text, CancellationToken cancellationToken)
    {
        using HttpRequestMessage message = api.Authorized(HttpMethod.Post, AgentTestReplies.SendPath(agentId));
        message.Content = JsonContent.Create(new { sessionId, text });
        using HttpResponseMessage response = await api.SendAsync(message, cancellationToken, session);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(await RefusalAsync(response, cancellationToken), null, response.StatusCode);
        Sent sent = await response.Content.ReadFromJsonAsync<Sent>(cancellationToken) ?? throw new HttpRequestException("The API returned nothing.");
        return sent.MessageId;
    }

    // The AI service reads the session back for the signed-in person, with the token as it is now (it may have been renewed).
    private async Task<AgentTestHistory> ReadHistoryAsync(string path, CancellationToken cancellationToken)
    {
        string token = api.Current?.Token ?? throw new InvalidOperationException("Sign in to test your agent.");
        using HttpRequestMessage message = new(HttpMethod.Get, path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Omni.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The AI service answered {(int)response.StatusCode}.", null, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<AgentTestHistory>(cancellationToken) ?? new AgentTestHistory([]);
    }

    // A refused message's reason, for the ones written for people (400: the message itself); else its status.
    private static async Task<string> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            try
            {
                using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("message", out JsonElement said)
                    && said.GetString() is { Length: > 0 } reason)
                    return reason;
            }
            catch (JsonException) { }
        }
        return $"The API answered {(int)response.StatusCode}.";
    }

    private sealed record Sent(string MessageId);
}
