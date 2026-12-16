using System.Net.Http.Headers;
using System.Net.Http.Json;
using Parrot.Web.Features.Dashboard.Knowledge;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.AiAgents;

public enum AgentTestOutcome { Answered, Escalated, NoAnswer }

/// <summary>A published knowledge item the answer drew on.</summary>
public sealed record AgentTestKnowledge(string ItemId, string Text);

/// <summary>Why the agent would have handed a real customer to the team.</summary>
public sealed record AgentTestEscalation(string? Reason, string? Summary);

/// <summary>The agent's reply to one test message, and how it was made.</summary>
public sealed record AgentTestReply(
    string MessageId,
    string Text,
    AgentTestOutcome Outcome,
    IReadOnlyList<string> Tools,
    IReadOnlyList<AgentTestKnowledge> KnowledgeUsed,
    AgentTestEscalation? Escalation);

/// <summary>The session has more messages than the AI service reads back at once, so a new reply can't be found.</summary>
public sealed class AgentTestSessionFullException() : Exception("The test chat is full.");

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
    public const int HistoryLimit = 100;

    public bool Enabled => OmniKnowledgeMemory.IsOn(configuration, "OmniAi:AgentTest");

    /// <summary>How often the history is read while a reply is coming.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a reply is waited for: tools and a model call can take a while.</summary>
    public TimeSpan GiveUpAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A new conversation: one each time the panel opens or starts over.</summary>
    public static string NewSessionId() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Sends the message and waits for the agent's reply. Throws ApiException when the API refuses the message (404
    /// for an agent not found, 429 for too many), TimeoutException when no reply came in time, and
    /// <see cref="AgentTestSessionFullException"/> when the session is too long to find it in.
    /// </summary>
    public async Task<AgentTestReply> SendAsync(string agentId, string sessionId, string text, CancellationToken cancellationToken = default)
    {
        string messageId = await PostAsync(agentId, sessionId, text, cancellationToken);
        return await WaitForReplyAsync(agentId, sessionId, messageId, cancellationToken);
    }

    private async Task<string> PostAsync(string agentId, string sessionId, string text, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"api/agents/{Uri.EscapeDataString(agentId)}/test/messages")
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

    private async Task<AgentTestReply> WaitForReplyAsync(string agentId, string sessionId, string messageId, CancellationToken cancellationToken)
    {
        string path = $"api/v1/agents/{Uri.EscapeDataString(agentId)}/test/sessions/{Uri.EscapeDataString(sessionId)}/messages?limit={HistoryLimit}";
        DateTime giveUpAt = DateTime.UtcNow + GiveUpAfter;
        while (true)
        {
            await Task.Delay(PollEvery, cancellationToken);
            HistoryBody history = await omni.GetAsync<HistoryBody>(path, cancellationToken);
            if (Find(history.Items ?? [], messageId) is { } reply) return reply;
            if ((history.Items?.Count ?? 0) >= HistoryLimit) throw new AgentTestSessionFullException();
            if (DateTime.UtcNow >= giveUpAt) throw new TimeoutException("No reply came in time.");
        }
    }

    // The reply to this message: one that says it answers it, else the agent's first message after it (the screen
    // sends one message at a time, so nothing else answers in between).
    private static AgentTestReply? Find(IReadOnlyList<HistoryItem> items, string messageId)
    {
        HistoryItem? reply = items.FirstOrDefault(item => item.Role == "ai" && item.InReplyTo == messageId);
        if (reply is null)
        {
            int sent = items.ToList().FindIndex(item => item.MessageId == messageId);
            if (sent < 0) return null;
            reply = items.Skip(sent + 1).FirstOrDefault(item => item.Role == "ai");
        }
        return reply is null ? null : ToReply(reply);
    }

    private static AgentTestReply ToReply(HistoryItem item) => new(
        item.MessageId ?? string.Empty,
        item.Text ?? string.Empty,
        item.Outcome switch { "escalated" => AgentTestOutcome.Escalated, "no_answer" => AgentTestOutcome.NoAnswer, _ => AgentTestOutcome.Answered },
        item.Tools ?? [],
        (item.KnowledgeUsed ?? []).Where(used => !string.IsNullOrWhiteSpace(used.Text)).Select(used => new AgentTestKnowledge(used.ItemId ?? string.Empty, used.Text!)).ToList(),
        item.Escalation is { } escalation ? new AgentTestEscalation(escalation.Reason, escalation.Summary) : null);

    private sealed record SentBody(string MessageId);

    private sealed record HistoryBody(List<HistoryItem>? Items);

    private sealed record HistoryItem(string? MessageId, string? Role, string? Text, string? Outcome, List<string>? Tools,
        List<KnowledgeBody>? KnowledgeUsed, EscalationBody? Escalation, string? InReplyTo = null);

    private sealed record KnowledgeBody(string? ItemId, string? Text);

    private sealed record EscalationBody(string? Reason, string? Summary);
}
