using System.Text.Json;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;
using Parrot.Web.Services;

namespace Parrot.Mobile.AppHost;

public sealed partial class ApiMobileAgentDirectory
{
    private static AiAgent ToAgent(AgentRow row, IEnumerable<string> enabled)
    {
        var settings = row.Settings is { ValueKind: JsonValueKind.Object } value ? value : default;
        var useCase = row.UseCase ?? AgentUseCase.Custom;
        return new()
        {
            Id = row.AgentId!,
            Name = row.Name!,
            Description = row.Description ?? "",
            Mascot = MascotOf(row.Avatar),
            HumanTakeover = row.HumanTakeover ?? false,
            IsActive = row.IsLive is true,
            IsDraft = row.Status == "draft",
            Settings = new()
            {
                UseCase = useCase, CustomRole = row.Role ?? "", Role = AgentUseCase.Of(useCase)?.Role ?? AgentRoleTemplate.Custom,
                Website = row.Website ?? "", Industry = row.Industry,
                Brief = string.IsNullOrWhiteSpace(row.Brief) ? null : new() { Summary = row.Brief },
                Tone = AsEnum(Text(settings, "tone"), AgentVoicePreset.Warm),
                Length = AsEnum(Text(settings, "length"), AgentResponseLength.Balanced),
                Emoji = AsEnum(Text(settings, "emoji"), AgentEmojiUsage.Light),
                Greeting = Text(settings, "greeting"), AvoidPhrases = Items(settings, "avoid_phrases"),
                HandoverTo = Text(settings, "handover_to"), HandoverMode = Text(settings, "handover_mode"),
                CanOfferDiscounts = Flag(settings, "can_offer_discounts"), CanApproveRefunds = Flag(settings, "can_approve_refunds"),
                CanRecommend = Flag(settings, "can_recommend", true), CanCheckOrders = Flag(settings, "can_check_orders"),
                CanTakeDetails = Flag(settings, "can_take_details", true), HandOverWhenUpset = Flag(settings, "hand_over_when_upset", true),
                HandOverAfterMisses = Flag(settings, "hand_over_after_misses", true), HandOverBigOrders = Flag(settings, "hand_over_big_orders"),
                BigOrderNaira = At(settings, "big_order_naira") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var amount) ? amount : 50000,
                BigOrderCurrency = string.IsNullOrWhiteSpace(Text(settings, "big_order_currency")) ? null : Text(settings, "big_order_currency"),
                Notes = Text(settings, "notes"), LeftOut = Items(settings, "left_out")
                    .Select(key => Enum.TryParse<KnowledgeTopic>(key, true, out var topic) && Enum.IsDefined(topic) ? (KnowledgeTopic?)topic : null)
                    .OfType<KnowledgeTopic>().ToList(),
            },
            Channels = enabled.Select(key => key.ToLowerInvariant()).Distinct()
                .Select(key => new AgentChannel { Key = key, IsEnabled = true }).ToList(),
            JobSummary = row.JobSummary?.Trim() ?? "",
        };
    }

    // Its look, as the web reads it (AgentMapping.MascotOf): a saved look, or an older agent's picture by its address or
    // name, else the first character. An address never reaches the face as if it were a look.
    private static string MascotOf(string? avatar) => string.IsNullOrWhiteSpace(avatar) ? AgentBuilderCopy.Mascots[0]
        : AgentLooks.IsLook(avatar) ? avatar
        : AgentBuilderCopy.Mascots.FirstOrDefault(mascot => string.Equals(AgentBuilderCopy.MascotImage(mascot), avatar, StringComparison.OrdinalIgnoreCase))
        ?? AgentBuilderCopy.Mascots.FirstOrDefault(mascot => string.Equals(mascot, avatar, StringComparison.OrdinalIgnoreCase))
        ?? AgentBuilderCopy.Mascots[0];

    private static Dictionary<string, object?> Fields(AiAgent agent) => new()
    {
        ["name"] = agent.Name.Trim(), ["description"] = agent.Description, ["avatar"] = AgentLooks.Key(agent.Mascot),
        ["use_case"] = agent.Settings.UseCase ?? AgentUseCase.Custom,
        // For a standard job this is not a custom description, and a blank value clears it.
        ["role"] = string.IsNullOrWhiteSpace(agent.Settings.CustomRole) ? null : agent.Settings.CustomRole.Trim(),
        ["brief"] = agent.Settings.Brief?.ToInstructions() ?? "",
        ["industry"] = agent.Settings.Industry ?? "", ["website"] = agent.Settings.Website,
        ["human_takeover"] = agent.HumanTakeover,
    };

    private static Dictionary<string, object?> Settings(AgentSettings s) => new()
    {
        ["tone"] = Word(s.Tone), ["length"] = Word(s.Length), ["emoji"] = Word(s.Emoji),
        ["greeting"] = s.Greeting, ["avoid_phrases"] = s.AvoidPhrases.ToArray(), ["handover_to"] = s.HandoverTo,
        ["can_offer_discounts"] = s.CanOfferDiscounts, ["can_approve_refunds"] = s.CanApproveRefunds,
        ["can_recommend"] = s.CanRecommend, ["can_check_orders"] = s.CanCheckOrders, ["can_take_details"] = s.CanTakeDetails,
        ["hand_over_when_upset"] = s.HandOverWhenUpset, ["hand_over_after_misses"] = s.HandOverAfterMisses,
        ["hand_over_big_orders"] = s.HandOverBigOrders, ["big_order_naira"] = s.BigOrderNaira,
        ["notes"] = s.Notes, ["left_out"] = s.LeftOut.Select(Word).ToArray(),
    };

    private static Dictionary<string, object?> Delta(Dictionary<string, object?> before, Dictionary<string, object?> after) =>
        after.Where(field => !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(before[field.Key], Json),
                JsonSerializer.SerializeToElement(field.Value, Json))).ToDictionary(field => field.Key, field => field.Value);

    private static JsonElement At(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;
    private static string Text(JsonElement obj, string name) => At(obj, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";
    private static bool Flag(JsonElement obj, string name, bool fallback = false) => At(obj, name).ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => fallback };
    private static List<string> Items(JsonElement obj, string name) => At(obj, name) is { ValueKind: JsonValueKind.Array } value
        ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList() : [];
    private static T AsEnum<T>(string word, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(word, true, out var value) && Enum.IsDefined(value) ? value : fallback;
    private static string Word<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}
