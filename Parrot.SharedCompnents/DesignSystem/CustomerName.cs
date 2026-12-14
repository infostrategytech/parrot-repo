namespace Parrot.SharedComponents.DesignSystem;

/// <summary>
/// The name a customer is shown by (designer, 8 December 2026: a WhatsApp profile named "." showed as "." with a blank
/// avatar). A name with no letter or digit in it says nothing, so the customer is shown by their number instead
/// (WhatsApp senders are phone numbers), or as "Customer".
/// </summary>
public static class CustomerName
{
    public static string Shown(string? name, string? sender = null, string? channel = null)
    {
        var plain = name?.Normalize(System.Text.NormalizationForm.FormKC).Trim() ?? "";
        if (plain.Any(char.IsLetterOrDigit)) return Readable(name!.Trim());
        var digits = new string((sender ?? "").Where(char.IsDigit).ToArray());
        return string.Equals(channel, "whatsapp", StringComparison.OrdinalIgnoreCase) && digits.Length >= 7 ? Readable($"+{digits}") : "Customer";
    }

    /// <summary>True for a name that is only a phone number ("+2349158464937"), which has no initials to show.</summary>
    public static bool IsNumber(string? name) => !string.IsNullOrWhiteSpace(name) && name.All(c => char.IsDigit(c) || c is '+' or ' ' or '-' or '(' or ')')
        && name.Count(char.IsDigit) >= 7;

    /// <summary>
    /// A Nigerian number grouped as people write it (designer, 13 December 2026): "+234 915 846 4937", "0915 846 4937".
    /// Anything else stays as it came.
    /// </summary>
    public static string Readable(string name)
    {
        if (!IsNumber(name)) return name;
        var digits = new string(name.Where(char.IsDigit).ToArray());
        if (digits.Length == 13 && digits.StartsWith("234", StringComparison.Ordinal)) return $"+234 {digits[3..6]} {digits[6..9]} {digits[9..]}";
        if (digits.Length == 11 && digits[0] == '0') return $"{digits[..4]} {digits[4..7]} {digits[7..]}";
        return name;
    }
}
