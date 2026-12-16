using System.Text.Json;

namespace Parrot.Application.Messaging;

/// <summary>
/// The owner's test chats ("Test as a customer", for an agent or for the business's knowledge) travel on the persisted
/// topic beside customers' messages, for the AI service to answer. They are no inbox message: their source is "web"
/// and their comms type a test's, which an inbox message can't have, so a reader of inbox messages tells them apart
/// before reading one as <see cref="MessagePersisted"/>.
/// </summary>
public static class TestMessages
{
    private static readonly HashSet<string> TestCommsTypes = new(StringComparer.Ordinal) { "AgentTest", "BusinessKnowledgeTest" };

    /// <summary>True for a test chat's message: marked isDemo, or carrying a test's comms type.</summary>
    public static bool IsTest(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object)
            return false;
        if (data.TryGetProperty("isDemo", out JsonElement demo) && demo.ValueKind == JsonValueKind.True)
            return true;
        return data.TryGetProperty("commsType", out JsonElement comms) && comms.ValueKind == JsonValueKind.String
            && TestCommsTypes.Contains(comms.GetString()!);
    }
}
