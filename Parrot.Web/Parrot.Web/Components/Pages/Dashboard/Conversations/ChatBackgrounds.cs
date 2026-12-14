namespace Parrot.Web.Components.Pages.Dashboard.Conversations;

/// <summary>
/// The chat's background, chosen by each person (designer, 9 December 2026, after comparing them; Petals left out): Mist,
/// the brand's soft wash at the top, as the phone's main sections; Dots, an even faint grid; Doodles, a seller's line
/// drawings; Plain, none. Kept in the browser: the API has nowhere to keep a person's display settings yet.
/// </summary>
public static class ChatBackgrounds
{
    public const string StorageKey = "yara.chat.background";
    public const string Default = "mist";

    public static IReadOnlyList<(string Value, string Label)> All { get; } = [("mist", "Mist"), ("dots", "Dots"), ("doodles", "Doodles"), ("plain", "Plain")];

    /// <summary>A kept choice that is still offered; anything else (Petals, a typo) gives nothing, so the default stays.</summary>
    public static string? Known(string? value) => All.Any(option => option.Value == value) ? value : null;
}
