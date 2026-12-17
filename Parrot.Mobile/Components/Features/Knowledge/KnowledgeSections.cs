using Parrot.Web.Features.Dashboard.Knowledge;
using Parrot.Web.Services;

namespace Parrot.Mobile.Components.Features.Knowledge;

/// <summary>One part of the business knowledge: its heading, topic, summary and latest change.</summary>
public sealed record KnowledgeSection(string Label, KnowledgeTopic Topic, string Summary, KnowledgeFact Latest, IReadOnlyList<KnowledgeFact> Facts)
{
    /// <summary>The summary in short paragraphs, three details each, as the web reads it (designer, 15 December 2026).</summary>
    public IReadOnlyList<string> Paragraphs
    {
        get
        {
            var details = Facts.Select(fact => fact.Text.Trim()).Where(text => text.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            return details.Count == 0 ? [Summary] : [.. details.Chunk(3).Select(chunk => string.Join(" ", chunk))];
        }
    }
}

/// <summary>
/// The web Knowledge page's sections and words (KnowledgeMemory.razor), shared by the phone's list and section page so
/// both say the same thing: the usual order, the demo's summary, the test page's topic tint and "Updated …".
/// </summary>
public static class KnowledgeSections
{
    private static readonly string[] Usual =
    [
        "About the business", "Products", "Prices and offers", "Delivery", "Payment", "Hours and contact",
        "Returns", "Policies", "Product care", "Handing over",
    ];

    public static IReadOnlyList<KnowledgeFact> Known(KnowledgeSnapshot snapshot) => [.. snapshot.Facts.Where(fact => fact.State == FactState.Known)];

    /// <summary>Found details to confirm, customers' questions and conflicts: the things to check.</summary>
    public static int ToCheck(KnowledgeSnapshot snapshot) =>
        snapshot.Conflicts.Count + snapshot.Questions.Count + snapshot.Facts.Count(fact => fact.State == FactState.ToConfirm);

    public static IReadOnlyList<KnowledgeSection> From(KnowledgeSnapshot snapshot) =>
    [
        .. Known(snapshot).GroupBy(fact => fact.Label)
            .Select(group =>
            {
                var facts = group.OrderBy(fact => fact.UpdatedAt).ToList();
                return new KnowledgeSection(group.Key, facts[^1].Topic, Summarise(facts), facts[^1], facts);
            })
            .OrderBy(section => Order(section.Label))
            .ThenBy(section => section.Label, StringComparer.CurrentCultureIgnoreCase),
    ];

    private static int Order(string label) => label == "Other" ? int.MaxValue : Array.IndexOf(Usual, label) is var index and >= 0 ? index : Usual.Length;

    // The demo's summary: the section's details, as one paragraph. The knowledge service writes this.
    private static string Summarise(IReadOnlyList<KnowledgeFact> facts) =>
        string.Join(" ", facts.Select(fact => fact.Text.Trim()).Where(text => text.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase));

    public static string Tone(KnowledgeTopic topic) => topic switch
    {
        KnowledgeTopic.Prices or KnowledgeTopic.Payment => "is-amber",
        KnowledgeTopic.Delivery or KnowledgeTopic.Hours => "is-teal",
        KnowledgeTopic.Returns or KnowledgeTopic.Handover => "is-violet",
        _ => "is-cyan",
    };

    public static string Updated(KnowledgeFact fact)
    {
        var days = (int)Math.Floor((DateTimeOffset.UtcNow - fact.UpdatedAt).TotalDays);
        return "Updated " + (days switch { <= 0 => "today", 1 => "yesterday", < 7 => $"{days} days ago", < 14 => "last week", _ => fact.UpdatedAt.ToLocalTime().ToString("d MMM") });
    }

    public static string Added(IReadOnlyList<KnowledgeFact> saved)
    {
        var labels = saved.Select(fact => fact.Label).Distinct().ToList();
        var where = labels.Count == 1 ? labels[0] : string.Join(", ", labels[..^1]) + " and " + labels[^1];
        return $"Added to {where}.";
    }
}
