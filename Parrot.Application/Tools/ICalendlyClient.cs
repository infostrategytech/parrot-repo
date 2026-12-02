namespace Parrot.Application.Tools;

/// <summary>An event type (service) on a Calendly account. Uri is the stable Calendly resource identifier.</summary>
public sealed record CalendlyEventType(
    string Uri,
    string Name,
    string SchedulingUrl,
    int DurationMinutes,
    bool Active,
    bool Hidden,
    bool Paid);

/// <summary>Basic information about a Calendly user, used to scope event type queries.</summary>
public sealed record CalendlyUser(string Uri, string Email, string OrganizationUri);

/// <summary>A generated one-time Calendly scheduling link for a specific event type.</summary>
public sealed record CalendlySchedulingLink(string BookingUrl);

/// <summary>Why a Calendly API call failed.</summary>
public enum CalendlyFailure
{
    /// <summary>The access token was rejected (401): a fresh one may still work.</summary>
    TokenRejected,

    /// <summary>The account no longer lets Parrot make this call: it needs reconnecting.</summary>
    AccessLost,

    /// <summary>The plan does not support this operation (e.g. scheduling links require a paid plan).</summary>
    PlanNotSupported,

    /// <summary>Too many requests or Calendly is having trouble.</summary>
    Busy,

    /// <summary>Anything else.</summary>
    Failed,
}

/// <summary>Calendly refused or couldn't be reached. The message is for logs; it never carries token details.</summary>
public sealed class CalendlyException(CalendlyFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public CalendlyFailure Failure { get; } = failure;
}

/// <summary>Calendly's REST API, for one account's event types and scheduling links.</summary>
public interface ICalendlyClient
{
    /// <summary>Returns the authenticated user's profile. Throws CalendlyException.</summary>
    Task<CalendlyUser> GetCurrentUserAsync(string accessToken, CancellationToken ct);

    /// <summary>Returns all active event types for the given user. Throws CalendlyException.</summary>
    Task<IReadOnlyList<CalendlyEventType>> GetEventTypesAsync(string accessToken, string userUri, CancellationToken ct);

    /// <summary>Creates a one-time scheduling link for a specific event type. Throws CalendlyException with
    /// PlanNotSupported when the account plan doesn't allow it; fall back to the event type's SchedulingUrl.</summary>
    Task<CalendlySchedulingLink> CreateSchedulingLinkAsync(string accessToken, string eventTypeUri, CancellationToken ct);
}
