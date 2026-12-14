namespace Parrot.Application.Tools;

/// <summary>The signed-in Cal.com account: its username (event types are looked up by it), email and time zone.</summary>
public sealed record CalComUser(string Username, string Email, string? TimeZone);

/// <summary>An event type (service) on a Cal.com account. Id is Cal.com's number for it.</summary>
public sealed record CalComEventType(long Id, string Slug, string Name, int DurationMinutes, string BookingUrl, bool Hidden);

/// <summary>Why a Cal.com API call failed.</summary>
public enum CalComFailure
{
    /// <summary>The access token was rejected (401).</summary>
    TokenRejected,

    /// <summary>The account no longer lets Parrot make this call (403): it needs signing in again.</summary>
    AccessLost,

    /// <summary>Too many requests or Cal.com is having trouble.</summary>
    Busy,

    /// <summary>Anything else.</summary>
    Failed,
}

/// <summary>Cal.com refused or couldn't be reached. The message is for logs; it never carries token details.</summary>
public sealed class CalComException(CalComFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public CalComFailure Failure { get; } = failure;
}

/// <summary>Cal.com's API v2, for one account's profile and event types.</summary>
public interface ICalComClient
{
    /// <summary>Returns the signed-in account. Throws CalComException.</summary>
    Task<CalComUser> GetCurrentUserAsync(string accessToken, CancellationToken ct);

    /// <summary>Returns the account's event types. Throws CalComException.</summary>
    Task<IReadOnlyList<CalComEventType>> GetEventTypesAsync(string accessToken, string username, CancellationToken ct);
}
