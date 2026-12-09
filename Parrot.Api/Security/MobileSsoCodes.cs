using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace Parrot.Api.Security;

/// <summary>Who Google or Facebook said signed in, for the app to finish signing in as.</summary>
public sealed record MobileSsoGrant(string Email, string Provider, string ProviderKey);

/// <summary>
/// Google and Facebook sign-in from the phone app. The app opens the same sign-in as the web in the phone's browser,
/// with a PKCE code_challenge; at the end the browser is sent back to the app (<see cref="AppCallback"/>) with a
/// one-time code, not a session. The app trades the code, with the code_verifier only it holds, for its session at
/// POST /api/auth/sso/mobile/redeem. Another app catching the redirect gets a code it can't use, and the session is
/// made by the app's own request, so it's recorded as the phone, not the browser.
/// </summary>
public sealed class MobileSsoCodes(IDataProtectionProvider protection, IMemoryCache used)
{
    /// <summary>Where the browser goes back to the app. Fixed: never taken from the request.</summary>
    public const string AppCallback = "yara://auth";

    /// <summary>Carries the app's code_challenge through Google or Facebook, inside the protected OAuth state.</summary>
    public const string ChallengeItem = "yara.code_challenge";

    /// <summary>Long enough for the app to come back to the front and trade it; worthless soon after.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private const string Purpose = "Parrot.Api.MobileSso.v1";

    /// <summary>A PKCE S256 challenge: 32 bytes of SHA-256, base64url without padding.</summary>
    public static bool IsChallenge(string? value) =>
        value is { Length: 43 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>A code_verifier as RFC 7636 allows: 43 to 128 unreserved characters.</summary>
    public static bool IsVerifier(string? value) =>
        value is { Length: >= 43 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');

    public static string ChallengeFor(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>The app's challenge, when this sign-in was started by the app.</summary>
    public static string? ChallengeOf(AuthenticationProperties? properties) =>
        properties?.Items.TryGetValue(ChallengeItem, out string? challenge) == true && IsChallenge(challenge) ? challenge : null;

    /// <summary>Back to the app with an error code it understands (the same ones the web's login page gets).</summary>
    public static string ErrorRedirect(string error) => $"{AppCallback}?error={Uri.EscapeDataString(error)}";

    public string Issue(MobileSsoGrant grant, string challenge)
    {
        Ticket ticket = new(grant.Email, grant.Provider, grant.ProviderKey, challenge, Guid.NewGuid().ToString("N"));
        string payload = JsonSerializer.Serialize(ticket);
        return Protector().Protect(payload, Lifetime);
    }

    public string RedirectFor(MobileSsoGrant grant, string challenge) =>
        $"{AppCallback}?code={Uri.EscapeDataString(Issue(grant, challenge))}";

    /// <summary>The sign-in the code stands for; null when it's unknown, expired, already used, or the verifier doesn't match.</summary>
    public MobileSsoGrant? Redeem(string? code, string? verifier)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 4096 || !IsVerifier(verifier))
        {
            return null;
        }

        Ticket? ticket;
        try
        {
            ticket = JsonSerializer.Deserialize<Ticket>(Protector().Unprotect(code, out _));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return null;
        }

        if (ticket is null || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(ChallengeFor(verifier!)), Encoding.ASCII.GetBytes(ticket.Challenge)))
        {
            return null;
        }

        // Once only. Held a little past the code's lifetime, so it's gone before the entry is.
        string key = $"mobile-sso:{ticket.Nonce}";
        if (used.TryGetValue(key, out _))
        {
            return null;
        }

        used.Set(key, true, Lifetime + TimeSpan.FromMinutes(1));
        return new MobileSsoGrant(ticket.Email, ticket.Provider, ticket.ProviderKey);
    }

    private ITimeLimitedDataProtector Protector() => protection.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record Ticket(string Email, string Provider, string ProviderKey, string Challenge, string Nonce);
}
