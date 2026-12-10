namespace Parrot.Application.Tools;

/// <summary>What Google gave back for a sign-in. Scopes: what the person allowed (they can untick some).
/// Email: the Google account, to show which one is connected.</summary>
public sealed record GoogleGrant(string? RefreshToken, IReadOnlyList<string> Scopes, string? Email);

/// <summary>A short-lived token for Google's APIs, how long Google said it lasts, and the scopes it carries (empty when
/// Google didn't say).</summary>
public sealed record GoogleAccessToken(string Token, TimeSpan Lifetime, IReadOnlyList<string> Scopes);

/// <summary>Google's OAuth endpoints, for connecting a workspace's Google account.</summary>
public interface IGoogleOAuthClient
{
    /// <summary>Swaps the code Google sent back for tokens. Throws GoogleOAuthException when Google refuses.</summary>
    Task<GoogleGrant> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct);

    /// <summary>A short-lived access token for calling Google's APIs. Throws GoogleAccessRevokedException when the
    /// account no longer lets Parrot in (it needs reconnecting), GoogleOAuthException for anything else.</summary>
    Task<GoogleAccessToken> RefreshAsync(string refreshToken, CancellationToken ct);

}

/// <summary>Google refused or couldn't be reached. The message is for logs; it never carries a token.</summary>
public class GoogleOAuthException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Google says the token is no good any more (access removed, password changed, unused too long).</summary>
public sealed class GoogleAccessRevokedException(string message) : GoogleOAuthException(message);
