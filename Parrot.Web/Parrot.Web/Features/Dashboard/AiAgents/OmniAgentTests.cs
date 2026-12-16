using System.Net.Http.Headers;
using System.Net.Http.Json;
using Parrot.Web.Features.Dashboard.Knowledge;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.AiAgents;

/// <summary>
/// "Test as a customer" for one agent, answered by the AI service through the agent's real answer path (Omni handover,
/// 11 December 2026). The message goes through Parrot's API, which checks the agent is the workspace's and hands it to
/// the AI service; the reply is read back from the session's history there, as the signed-in person, until it comes.
/// Reading it back rather than having it pushed works however many API instances run. On when the web app's
/// configuration says "OmniAi": { "AgentTest": true } (or OmniAi__AgentTest=true).
/// </summary>
public sealed class OmniAgentTests(HttpClient parrotApi, OmniAiClient omni, IConfiguration configuration)
{
    /// <summary>The most of a session the AI service reads back in one go.</summary>
    public const int HistoryLimit = AgentTestReplies.HistoryLimit;

    public bool Enabled => OmniKnowledgeMemory.IsOn(configuration, "OmniAi:AgentTest");

    /// <summary>How often the history is read while a reply is coming.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a reply is waited for: tools and a model call can take a while.</summary>
    public TimeSpan GiveUpAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A new conversation: one each time the panel opens or starts over.</summary>
    public static string NewSessionId() => AgentTestReplies.NewSessionId();

    /// <summary>
    /// Sends the message and waits for the agent's reply. Throws ApiException when the API refuses the message (404
    /// for an agent not found, 429 for too many), TimeoutException when no reply came in time, and
    /// <see cref="AgentTestSessionFullException"/> when the session is too long to find it in.
    /// </summary>
    public async Task<AgentTestReply> SendAsync(string agentId, string sessionId, string text, CancellationToken cancellationToken = default)
    {
        string messageId = await PostAsync(agentId, sessionId, text, cancellationToken);
        string path = AgentTestReplies.HistoryPath(agentId, sessionId);
        return await AgentTestReplies.WaitForReplyAsync(token => omni.GetAsync<AgentTestHistory>(path, token), messageId, PollEvery, GiveUpAfter, cancellationToken);
    }

    private async Task<string> PostAsync(string agentId, string sessionId, string text, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, AgentTestReplies.SendPath(agentId))
        {
            Content = JsonContent.Create(new { sessionId, text }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", omni.Token);
        using HttpResponseMessage response = await parrotApi.SendAsync(request, cancellationToken);
        await response.EnsureApiSuccessAsync();
        SentBody sent = await response.Content.ReadFromJsonAsync<SentBody>(cancellationToken)
            ?? throw new HttpRequestException("The API returned an empty response.");
        return sent.MessageId;
    }

    private sealed record SentBody(string MessageId);
}
