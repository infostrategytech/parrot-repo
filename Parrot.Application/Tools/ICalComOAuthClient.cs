namespace Parrot.Application.Tools;

/// <summary>What Cal.com's token endpoint gives. Scopes: what the person allowed, as Cal.com lists them (empty when it
/// doesn't say). RefreshToken: Cal.com rotates it on every refresh, so the one given must replace the one kept.</summary>
public sealed record CalComGrant(string AccessToken, string RefreshToken, TimeSpan Lifetime, IReadOnlyList<string> Scopes);

/// <summary>Cal.com refused or couldn't be reached at its token endpoint. The message never carries a token.</summary>
public class CalComOAuthException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Cal.com no longer accepts the refresh token (invalid_grant): only signing in again fixes it.</summary>
public sealed class CalComAccessRevokedException(string message) : CalComOAuthException(message);

/// <summary>Cal.com's OAuth token endpoint, as a confidential client (with its secret, no PKCE verifier).</summary>
public interface ICalComOAuthClient
{
    /// <summary>Exchanges an authorization code for access and refresh tokens. Throws CalComOAuthException.</summary>
    Task<CalComGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);

    /// <summary>Gets a fresh access token and the refresh token that now replaces this one. Throws
    /// CalComAccessRevokedException when the refresh token is no longer accepted, CalComOAuthException otherwise.</summary>
    Task<CalComGrant> RefreshAsync(string refreshToken, CancellationToken ct);
}
