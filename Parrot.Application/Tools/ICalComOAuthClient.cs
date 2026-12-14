namespace Parrot.Application.Tools;

/// <summary>What Cal.com's token endpoint gives after a code exchange. Scopes: what the person allowed, as Cal.com
/// lists them (empty when it doesn't say).</summary>
public sealed record CalComGrant(string AccessToken, string RefreshToken, TimeSpan Lifetime, IReadOnlyList<string> Scopes);

/// <summary>Cal.com refused or couldn't be reached during the code exchange. The message never carries a token.</summary>
public sealed class CalComOAuthException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Cal.com's OAuth token endpoint.</summary>
public interface ICalComOAuthClient
{
    /// <summary>Exchanges an authorization code for access and refresh tokens, as a confidential client (with its
    /// secret, no PKCE verifier). Throws CalComOAuthException on failure.</summary>
    Task<CalComGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);
}
