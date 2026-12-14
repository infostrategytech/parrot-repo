namespace Parrot.Web.Features.Settings;

/// <summary>
/// An address shown on a screen someone else might be looking at, as the code screens show where a code went:
/// "ada.obi@shop.ng" is "a*****i@shop.ng". Enough to recognise your own; not enough to read someone else's.
/// </summary>
public static class EmailMask
{
    public static string Mask(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "";
        string trimmed = email.Trim();
        int at = trimmed.LastIndexOf('@');
        if (at <= 0) return trimmed;

        string local = trimmed[..at];
        string domain = trimmed[at..];
        string shown = local.Length switch
        {
            1 => "*",
            2 => $"{local[0]}*",
            _ => $"{local[0]}{new string('*', Math.Min(local.Length - 2, 6))}{local[^1]}",
        };
        return shown + domain;
    }
}
