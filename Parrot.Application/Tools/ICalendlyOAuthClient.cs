namespace Parrot.Application.Tools;

/// <summary>The access token Calendly gives after a refresh. Lifetime is typically 2 hours.</summary>
public sealed record CalendlyAccessToken(string Token, TimeSpan Lifetime);

/// <summary>What Calendly's token endpoint gives after a code exchange.</summary>
public sealed record CalendlyGrant(string AccessToken, string RefreshToken, TimeSpan Lifetime);

/// <summary>Calendly refused or couldn't be reached during token exchange or refresh.</summary>
public class CalendlyOAuthException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The access token is no longer valid: the user revoked Parrot's access in Calendly.</summary>
public sealed class CalendlyAccessRevokedException(string message) : CalendlyOAuthException(message);

/// <summary>Calendly's OAuth token endpoint.</summary>
public interface ICalendlyOAuthClient
{
    /// <summary>Exchanges an authorization code for access and refresh tokens. Throws CalendlyOAuthException on failure.</summary>
    Task<CalendlyGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);

    /// <summary>Gets a fresh access token. Throws CalendlyAccessRevokedException when the user has revoked access.</summary>
    Task<CalendlyAccessToken> RefreshAsync(string refreshToken, CancellationToken ct);
}
