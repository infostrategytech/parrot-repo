using System.Text.Json.Serialization;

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

/// <summary>A test session's history as the AI service reads it back (GET api/v1/agents/{id}/test/sessions/{sid}/messages).</summary>
public sealed record AgentTestHistory([property: JsonPropertyName("items")] List<AgentTestHistoryItem>? Items);

public sealed record AgentTestHistoryItem(
    [property: JsonPropertyName("message_id")] string? MessageId,
    [property: JsonPropertyName("role")] string? Role,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("outcome")] string? Outcome,
    [property: JsonPropertyName("tools")] List<string>? Tools,
    [property: JsonPropertyName("knowledge_used")] List<AgentTestHistoryKnowledge>? KnowledgeUsed,
    [property: JsonPropertyName("escalation")] AgentTestHistoryEscalation? Escalation,
    [property: JsonPropertyName("in_reply_to")] string? InReplyTo = null);

public sealed record AgentTestHistoryKnowledge([property: JsonPropertyName("item_id")] string? ItemId, [property: JsonPropertyName("text")] string? Text);

public sealed record AgentTestHistoryEscalation([property: JsonPropertyName("reason")] string? Reason, [property: JsonPropertyName("summary")] string? Summary);

/// <summary>
/// "Test as a customer" over the AI service, the same on the web and the phone (Omni handover, 11 December 2026): the
/// message goes through Parrot's API, and the agent's reply is read back from the session's history until it comes.
/// </summary>
public static class AgentTestReplies
{
    /// <summary>The most of a session the AI service reads back in one go.</summary>
    public const int HistoryLimit = 100;

    /// <summary>A new conversation: one each time a test chat starts or starts over.</summary>
    public static string NewSessionId() => Guid.NewGuid().ToString("N");

    /// <summary>Where Parrot's API takes a test message for this agent.</summary>
    public static string SendPath(string agentId) => $"api/agents/{Uri.EscapeDataString(agentId)}/test/messages";

    /// <summary>Where the AI service reads the session back.</summary>
    public static string HistoryPath(string agentId, string sessionId) =>
        $"api/v1/agents/{Uri.EscapeDataString(agentId)}/test/sessions/{Uri.EscapeDataString(sessionId)}/messages?limit={HistoryLimit}";

    /// <summary>
    /// Reads the history every <paramref name="pollEvery"/> until the reply to <paramref name="messageId"/> is there.
    /// Throws TimeoutException when none came within <paramref name="giveUpAfter"/>, and
    /// <see cref="AgentTestSessionFullException"/> when the session is too long to find it in.
    /// </summary>
    public static async Task<AgentTestReply> WaitForReplyAsync(Func<CancellationToken, Task<AgentTestHistory>> readHistory, string messageId,
        TimeSpan pollEvery, TimeSpan giveUpAfter, CancellationToken cancellationToken = default)
    {
        DateTime giveUpAt = DateTime.UtcNow + giveUpAfter;
        while (true)
        {
            await Task.Delay(pollEvery, cancellationToken);
            AgentTestHistory history = await readHistory(cancellationToken);
            List<AgentTestHistoryItem> items = history.Items ?? [];
            if (Find(items, messageId) is { } reply) return reply;
            if (items.Count >= HistoryLimit) throw new AgentTestSessionFullException();
            if (DateTime.UtcNow >= giveUpAt) throw new TimeoutException("No reply came in time.");
        }
    }

    // The reply to this message: one that says it answers it, else the agent's first message after it (a test chat
    // sends one message at a time, so nothing else answers in between).
    public static AgentTestReply? Find(IReadOnlyList<AgentTestHistoryItem> items, string messageId)
    {
        AgentTestHistoryItem? reply = items.FirstOrDefault(item => item.Role == "ai" && item.InReplyTo == messageId);
        if (reply is null)
        {
            int sent = items.ToList().FindIndex(item => item.MessageId == messageId);
            if (sent < 0) return null;
            reply = items.Skip(sent + 1).FirstOrDefault(item => item.Role == "ai");
        }
        return reply is null ? null : ToReply(reply);
    }

    /// <summary>Why it would have handed a real customer over: the AI service's summary, else its reason.</summary>
    public static string HandoverNote(AgentTestReply reply) =>
        reply.Escalation?.Summary is { Length: > 0 } summary ? $"Why it would hand over: {summary}"
        : reply.Escalation?.Reason is { Length: > 0 } reason ? $"Why it would hand over: {reason}"
        : "With a real customer, this would go to your team.";

    /// <summary>A tool's name for people: orders.lookup reads "Orders lookup".</summary>
    public static string ToolName(string tool)
    {
        string words = tool.Replace('.', ' ').Replace('_', ' ').Replace('-', ' ').Trim();
        return words.Length == 0 ? tool : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>
    /// The reply in the phone's test chat's terms: what it went on, as one line under the bubble. A reply it couldn't
    /// give reads as not knowing (no Teach it the answer: it can also mean the agent can't be tested); only an
    /// answered reply counts as tested.
    /// </summary>
    public static AgentTryReply ToTryReply(AgentTestReply reply)
    {
        string text = reply.Text.Trim();
        return reply.Outcome switch
        {
            AgentTestOutcome.NoAnswer => new(text, "It didn't know how to answer this.", AgentTryBasis.Unknown, Answered: false),
            AgentTestOutcome.Escalated => new(text, HandoverNote(reply), AgentTryBasis.Brief, Answered: false),
            _ when reply.KnowledgeUsed.Count > 0 => new(text, $"From your business knowledge: “{reply.KnowledgeUsed[0].Text}”", AgentTryBasis.Knowledge),
            _ when reply.Tools.Count > 0 => new(text, $"Used: {string.Join(", ", reply.Tools.Select(ToolName))}", BasisOf(reply.Tools)),
            _ => new(text, "From its job and what your business has taught it.", AgentTryBasis.Brief),
        };
    }

    private static AgentTryBasis BasisOf(IReadOnlyList<string> tools) =>
        tools.Any(tool => tool.StartsWith("order", StringComparison.OrdinalIgnoreCase)) ? AgentTryBasis.Orders
        : tools.Any(tool => tool.Contains("calendar", StringComparison.OrdinalIgnoreCase) || tool.Contains("availability", StringComparison.OrdinalIgnoreCase)
            || tool.Contains("booking", StringComparison.OrdinalIgnoreCase)) ? AgentTryBasis.Calendar
        : tools.Any(tool => tool.StartsWith("product", StringComparison.OrdinalIgnoreCase) || tool.StartsWith("catalog", StringComparison.OrdinalIgnoreCase)) ? AgentTryBasis.Products
        : AgentTryBasis.Brief;

    private static AgentTestReply ToReply(AgentTestHistoryItem item) => new(
        item.MessageId ?? string.Empty,
        item.Text ?? string.Empty,
        item.Outcome switch { "escalated" => AgentTestOutcome.Escalated, "no_answer" => AgentTestOutcome.NoAnswer, _ => AgentTestOutcome.Answered },
        item.Tools ?? [],
        (item.KnowledgeUsed ?? []).Where(used => !string.IsNullOrWhiteSpace(used.Text)).Select(used => new AgentTestKnowledge(used.ItemId ?? string.Empty, used.Text!)).ToList(),
        item.Escalation is { } escalation ? new AgentTestEscalation(escalation.Reason, escalation.Summary) : null);
}
