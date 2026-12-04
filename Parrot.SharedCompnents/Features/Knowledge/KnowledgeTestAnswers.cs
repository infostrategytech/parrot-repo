using System.Text.RegularExpressions;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.Knowledge;

/// <summary>A test reply: what the AI would say, and the approved details it used (none when it doesn't know).</summary>
public sealed record KnowledgeTestAnswer(string Question, string Answer, IReadOnlyList<KnowledgeFact> Facts)
{
    public bool Knows => Facts.Count > 0;
}

/// <summary>
/// Test as a customer, on what the business's AI knows (the web's KnowledgeTest, shared with the phone so both answer
/// alike). The demo derives a grounded reply from approved details by matching words; production replaces Answer with
/// its knowledge-answer endpoint, which returns the details used with the answer.
/// </summary>
public static class KnowledgeTestAnswers
{
    public const string Unknown = "I don't have an approved answer for that yet. I'd hand this conversation to your team instead of guessing.";

    /// <summary>Questions to try, from the sections the AI knows, less those already asked.</summary>
    public static IReadOnlyList<string> Suggestions(IEnumerable<KnowledgeFact> facts, IEnumerable<string> asked, int count = 4)
    {
        var done = asked.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return [.. facts.Select(fact => KnowledgeTopics.Question(fact.Topic)).Distinct(StringComparer.CurrentCultureIgnoreCase).Where(question => !done.Contains(question)).Take(count)];
    }

    public static KnowledgeTestAnswer Answer(string question, IEnumerable<KnowledgeFact> facts)
    {
        var known = facts.ToList();
        // A question to try is one of a section's own: it's answered from that section, never "I don't know".
        if (known.Where(fact => string.Equals(KnowledgeTopics.Question(fact.Topic), question.Trim(), StringComparison.CurrentCultureIgnoreCase))
                 .OrderByDescending(fact => fact.UpdatedAt).Take(2).ToList() is { Count: > 0 } section)
            return new KnowledgeTestAnswer(question, string.Join(" ", section.Select(fact => fact.Text)), section);
        var words = Words(question).ToHashSet();
        var matches = known
            .Select(fact => (fact, score: Words(fact.Text).Count(words.Contains)))
            .Where(entry => entry.score > 0)
            .OrderByDescending(entry => entry.score)
            .Take(2)
            .Select(entry => entry.fact)
            .ToList();
        return new KnowledgeTestAnswer(question, matches.Count > 0 ? string.Join(" ", matches.Select(fact => fact.Text)) : Unknown, matches);
    }

    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "or", "to", "of", "in", "on", "for", "is", "are", "do", "does", "you", "your", "we", "our",
        "can", "i", "it", "my", "me", "with", "how", "what", "when", "where", "much", "any", "if", "be", "have", "has", "there", "outside", "inside",
    };

    private static readonly Dictionary<string, string> Same = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ship"] = "deliver", ["shipping"] = "deliver", ["delivery"] = "deliver", ["send"] = "deliver", ["nationwide"] = "deliver",
        ["payment"] = "pay", ["transfer"] = "pay", ["paid"] = "pay", ["refund"] = "return", ["exchange"] = "return",
        ["open"] = "hour", ["close"] = "hour", ["closed"] = "hour", ["cost"] = "price",
    };

    private static IEnumerable<string> Words(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\d₦]+")
            .Select(match => Same.TryGetValue(match.Value, out var same) ? same : match.Value.TrimEnd('s'))
            .Select(word => Same.TryGetValue(word, out var same) ? same : word)
            .Where(word => word.Length > 1 && !Common.Contains(word));
}
