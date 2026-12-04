namespace Parrot.Application.Auth;

public class JwtSettings
{
    public const string SectionName = "JwtSettings";

    public required string Secret { get; init; }

    public required string Issuer { get; init; }

    public required string Audience { get; init; }

    /// <summary>How long an access token lasts. Short: a client keeps going with its refresh token (AuthSessions).</summary>
    public int ExpirationInMinutes { get; init; } = 15;

    /// <summary>How long a session lasts unused: each refresh moves its end this far on.</summary>
    public int RefreshTokenDays { get; init; } = 30;
}
