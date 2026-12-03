namespace Parrot.Application.Contracts.Tools;

/// <summary>
/// Connecting a tool, as the connect window follows it. Id: the connection's own id. AuthorizationUrl: where to send
/// the browser to sign in, or null when nothing needs signing in. Authorized: the provider allowed it. Resources:
/// what was found in the account (for Google Calendar: the main calendar; for Calendly: the account's event types).
/// BooksInChat: Calendly's plan allows in-chat booking via scheduling links (always false for Google Calendar).
/// </summary>
public sealed record ToolSetupResponse(
    Guid Id,
    Guid ConnectionId,
    string ToolId,
    string? AuthorizationUrl,
    string? AccountName,
    bool Authorized,
    IReadOnlyList<string> Granted,
    IReadOnlyList<ToolResourceResponse> Resources,
    DateTime ExpiresAt,
    int ConnectionRevision,
    bool BooksInChat = false);

/// <summary>Something found in the connected account. Main: the account's main calendar. Hidden: a Calendly event type
/// kept off the public booking page. Paid: takes a deposit on Calendly. Detail: short descriptor shown under the name
/// (e.g. "30 min" for a Calendly event type).</summary>
public sealed record ToolResourceResponse(string Id, string Name, bool Main, bool Hidden = false, bool Paid = false, string? Detail = null);
