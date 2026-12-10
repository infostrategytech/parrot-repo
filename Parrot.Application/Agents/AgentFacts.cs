using Parrot.Application.Audit;
using Parrot.Application.DTOs.Agents;
using Parrot.Domain.Entities;

namespace Parrot.Application.Agents;

/// <summary>
/// An agent's setup as the activity log shows it, field by field in the words of the AI Agents screens, so an edit
/// can say what it changed ("Tone: Warm → Upbeat"). A field the log has no words for doesn't show; the look
/// (mascot) shows as changed without its address.
/// </summary>
internal sealed record AgentFacts(IReadOnlyList<(string Field, string? Value)> Fields)
{
    public static AgentFacts Of(Agent agent)
    {
        AgentSettingsDto s = AgentSettingsJson.Read(agent.SettingsJson);
        return new AgentFacts(
        [
            ("Name", agent.Name),
            ("Description", Text(agent.Description)),
            ("Look", agent.MascotUrl),
            ("Channels", List(agent.Channels.Select(Channel))),
            ("Can hand over to a person", YesNo(agent.SupportsHumanTakeover)),
            ("Job", s.Role == "Custom" && Text(s.CustomRole) is { } custom ? custom : s.Role),
            ("Hands customers to", Text(s.HandoverTo) ?? "The owner, in the Inbox"),
            ("Tone", s.Tone),
            ("Reply length", s.Length),
            ("Emoji", s.Emoji),
            ("Greeting", Text(s.Greeting)),
            ("Never says", List(s.AvoidPhrases)),
            ("Can offer discounts", YesNo(s.CanOfferDiscounts)),
            ("Can approve refunds", YesNo(s.CanApproveRefunds)),
            ("Can recommend products", YesNo(s.CanRecommend)),
            ("Can check orders", YesNo(s.CanCheckOrders)),
            ("Can place orders", YesNo(s.CanPlaceOrders)),
            ("Takes a name and number before handing over", YesNo(s.CanTakeDetails)),
            ("Hands over when a customer is upset", YesNo(s.HandOverWhenUpset)),
            ("Hands over after missed answers", YesNo(s.HandOverAfterMisses)),
            ("Hands over big orders", YesNo(s.HandOverBigOrders)),
            ("Big order from", $"₦{s.BigOrderNaira:N0}"),
            ("Notes", Text(s.Notes)),
            ("Leaves out", List(s.LeftOut)),
        ]);
    }

    /// <summary>What differs, in order. The look shows as changed rather than as two image addresses.</summary>
    public static IReadOnlyList<AuditChange> Changes(AgentFacts before, AgentFacts after)
    {
        List<AuditChange> changes = [];
        for (int i = 0; i < before.Fields.Count && i < after.Fields.Count; i++)
        {
            (string field, string? was) = before.Fields[i];
            string? now = after.Fields[i].Value;
            if (string.Equals(was, now, StringComparison.Ordinal))
            {
                continue;
            }

            changes.Add(field == "Look" ? new AuditChange(field, "Previous look", "New look") : new AuditChange(field, Clip(was), Clip(now)));
        }

        return changes;
    }

    // Long text (a description, notes) is kept to its start: the agent's own page has the rest.
    private const int MaxValue = 300;

    private static string? Clip(string? value) => value is { Length: > MaxValue } ? value[..(MaxValue - 1)] + "…" : value;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? List(IEnumerable<string> values)
    {
        List<string> items = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
        return items.Count == 0 ? null : string.Join(", ", items);
    }

    private static string YesNo(bool value) => value ? "Yes" : "No";

    private static string Channel(string key) => key switch
    {
        "whatsapp" => "WhatsApp",
        "instagram" => "Instagram",
        "facebook" => "Facebook",
        "tiktok" => "TikTok",
        "web" or "webchat" => "Website chat",
        _ => key,
    };
}
