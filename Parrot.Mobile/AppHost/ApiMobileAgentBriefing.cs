using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Test as a customer on the real app (designer, 8 December 2026: "the AI team have it, we just need to integrate it"):
/// a message goes to the AI service's turn (POST api/v1/agent/turn) on the "web" channel, which no deliverer sends
/// anywhere, so no customer sees it, and the agent's reply comes back. Each test is its own conversation (a new one when
/// the chat starts again). The rest of the briefing stays the basic one; the job is told through the AI service's own
/// conversation (orientation).
/// </summary>
public sealed class ApiMobileAgentBriefing(MobileApiSession api) : BasicAgentBriefing
{
    private static readonly HttpClient Calls = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://api.omni.irechargetech.com/"),
        Timeout = TimeSpan.FromSeconds(60),
    };

    // The test conversation for each agent; a chat starting again (one message so far) starts a new one.
    private readonly Dictionary<string, string> _conversations = new(StringComparer.Ordinal);

    public override bool CanTry => MobileBackend.Address == new Uri(MobileBackend.DefaultUrl) && api.Current is not null;

    public override async Task<AgentTryReply> TryAsync(AgentTryRequest request, CancellationToken cancellationToken = default)
    {
        MobileApiSessionData session = api.Current ?? throw new InvalidOperationException("Sign in to test your agent.");
        string agent = request.AgentId ?? request.AgentName;
        if (request.History.Count(turn => turn.FromCustomer) <= 1 || !_conversations.TryGetValue(agent, out string? conversation))
            _conversations[agent] = conversation = $"web:{session.CurrentWorkspaceId}:test:{agent}:{Guid.NewGuid():N}";

        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/agent/turn")
        {
            Content = JsonContent.Create(new TurnWire($"web:{Guid.NewGuid():N}", session.CurrentWorkspaceId, conversation, "web",
                $"test:{session.UserId}", request.Message, "Test customer", request.AgentId)),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        using HttpResponseMessage response = await Calls.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The AI service answered {(int)response.StatusCode}.", null, response.StatusCode);
        TurnResult result = await response.Content.ReadFromJsonAsync<TurnResult>(cancellationToken)
            ?? throw new HttpRequestException("The AI service returned nothing.");
        if (string.IsNullOrWhiteSpace(result.Reply)) throw new HttpRequestException($"No reply ({result.Status ?? result.Decision ?? "no status"}).");
        // What it decided, in the owner's words: answered from what it knows, or it would bring a person in.
        string why = result.Decision?.ToUpperInvariant() switch
        {
            "PERMIT" or "ANSWER" or "ALLOW" => "From its job and what your business has taught it.",
            "ESCALATE" or "HANDOFF" or "HANDOVER" => "It would bring a person in for this.",
            "DENY" or "REFUSE" => "It wouldn't answer this.",
            _ => "",
        };
        return new AgentTryReply(result.Reply.Trim(), why, AgentTryBasis.Brief);
    }

    // The AI service's ChannelMessage (as the API's AgentOrchestratorClient sends it), with the agent to answer.
    private sealed record TurnWire(
        [property: JsonPropertyName("message_id")] string MessageId,
        [property: JsonPropertyName("tenant_id")] string TenantId,
        [property: JsonPropertyName("conversation_key")] string ConversationKey,
        [property: JsonPropertyName("channel")] string Channel,
        [property: JsonPropertyName("customer_ref")] string CustomerRef,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("customer_name")] string? CustomerName,
        [property: JsonPropertyName("agent_id")] string? AgentId);

    private sealed record TurnResult(
        [property: JsonPropertyName("turn_id")] string? TurnId,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("decision")] string? Decision,
        [property: JsonPropertyName("reply")] string? Reply,
        [property: JsonPropertyName("confidence")] double? Confidence);
}
