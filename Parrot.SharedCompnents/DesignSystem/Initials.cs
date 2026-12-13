namespace Parrot.SharedComponents.DesignSystem;

/// <summary>
/// The letters an avatar shows for a name. Two at most: the first letter of
/// the first two words, or the first two letters of a single word. An email
/// address counts as a single word — the part before the @. Punctuation is ignored.
/// </summary>
public static class Initials
{
    public static string From(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        // A phone number has no initials: the avatar shows its person mark, as WhatsApp does (designer, 13 December 2026:
        // "+234…" showed "23").
        if (CustomerName.IsNumber(name)) return "";

        // Styled letters ("𝐁𝐛 𝐄𝐬𝐬𝐢𝐞𝐧", from an Instagram name) become plain ones first: they aren't letters to the
        // check below, and gave a blank avatar (designer, 8 December 2026).
        var local = name.Normalize(System.Text.NormalizationForm.FormKC).Trim();
        var at = local.IndexOf('@');
        if (at > 0) local = local[..at];

        // Letters first, so "Bisi (aso-ebi)" gives BA rather than "B(" and "Studio 360" ST rather than "S3" (designer,
        // 23 November 2026); a name of only digits keeps its digits.
        var parts = local.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        var words = parts.Select(word => new string(word.Where(char.IsLetter).ToArray())).Where(word => word.Length > 0).ToArray();
        if (words.Length == 0) words = parts.Select(word => new string(word.Where(char.IsLetterOrDigit).ToArray())).Where(word => word.Length > 0).ToArray();
        if (words.Length == 0) return "";
        if (words.Length == 1)
        {
            return words[0].Length >= 2
                ? words[0][..2].ToUpperInvariant()
                : words[0].ToUpperInvariant();
        }
        return string.Concat(words[0][0], words[1][0]).ToUpperInvariant();
    }
}
