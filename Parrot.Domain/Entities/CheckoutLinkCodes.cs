using System.Security.Cryptography;

namespace Parrot.Domain.Entities;

/// <summary>
/// The short code in a checkout link: ten letters and digits, from a cryptographic random source. 62^10 (about 8×10^17)
/// codes, so one can't be guessed or come up twice in practice. It's a pointer to the order, not a credential with
/// rights of its own: whether the checkout is open, paid or expired is the order's to say.
/// </summary>
public static class CheckoutLinkCodes
{
    public const int Length = 10;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    public static string New() => RandomNumberGenerator.GetString(Alphabet, Length);

    /// <summary>
    /// Whether <paramref name="value"/> has a code's shape: 8 to 16 letters and digits. A signed token (the long links
    /// sent before codes) has dots in it, so the two never mix. Orders the migration gave a code have 12 hex digits.
    /// </summary>
    public static bool IsCode(string? value) =>
        value is { Length: >= 8 and <= 16 } && value.All(char.IsAsciiLetterOrDigit);
}
