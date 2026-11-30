namespace Parrot.Application.Tools;

/// <summary>What Google gave back for a sign-in. Scopes: what the person allowed (they can untick some).
/// Email: the Google account, to show which one is connected.</summary>
public sealed record GoogleGrant(string? RefreshToken, IReadOnlyList<string> Scopes, string? Email);

/// <summary>Google's OAuth endpoints, for connecting a workspace's Google account.</summary>
public interface IGoogleOAuthClient
{
    /// <summary>Swaps the code Google sent back for tokens. Throws GoogleOAuthException when Google refuses.</summary>
    Task<GoogleGrant> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct);

    /// <summary>Ends Parrot's access with this token. Throws GoogleOAuthException when Google refuses.</summary>
    Task RevokeAsync(string token, CancellationToken ct);
}

/// <summary>Google refused or couldn't be reached. The message is for logs; it never carries a token.</summary>
public sealed class GoogleOAuthException(string message, Exception? inner = null) : Exception(message, inner);
