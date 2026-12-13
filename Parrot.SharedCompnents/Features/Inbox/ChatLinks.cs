using System.Text.RegularExpressions;

namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>
/// Web addresses in a message, so they can be tapped, shown as the customer wrote them (designer, 9 December 2026, as
/// Telegram does; the web and the phone alike). Only http, https and www. addresses; a sentence's closing full stop or
/// bracket is left out of the link.
/// </summary>
public static partial class ChatLinks
{
    [GeneratedRegex(@"\b(?:https?://|www\.)[^\s<>""]+[^\s<>"".,;:!?)\]'’]", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>The message in order: plain words (no link), and links with where they go.</summary>
    public static IEnumerable<(string Text, string? Href)> Split(string? text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var at = 0;
        foreach (Match link in Pattern().Matches(text))
        {
            if (link.Index > at) yield return (text[at..link.Index], null);
            var href = link.Value.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + link.Value : link.Value;
            yield return (link.Value, href);
            at = link.Index + link.Length;
        }
        if (at < text.Length) yield return (text[at..], null);
    }
}
