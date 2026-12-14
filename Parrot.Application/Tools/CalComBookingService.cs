using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// Booking through a workspace's Cal.com, for its agents. The workspace always comes from the caller (the agent's
/// service token); another workspace's Cal.com reads exactly like none. Services are the event types the owner chose
/// when connecting, kept on the connection, so offering them needs no call to Cal.com.
/// </summary>
public sealed class CalComBookingService(
    IToolConnectionRepository connections,
    IAppLogger<CalComBookingService> logger)
{
    public const string NotConnected = "Cal.com is not connected for this workspace. The owner can connect it on the Tools page.";
    public const string OptionNotFound = "Booking option not found.";

    public async Task<CalComStatusResponse> GetStatusAsync(string workspaceId, CancellationToken ct)
    {
        (ToolConnection? connection, CalComConnectionSettings? settings) = await FindAsync(workspaceId, ct);
        CalendarStatus status = connection switch
        {
            { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } when settings is { Pending: false } => CalendarStatus.Connected,
            { Status: ToolConnectionStatus.NeedsAttention } => CalendarStatus.NeedsAttention,
            _ => CalendarStatus.NotConnected,
        };

        IReadOnlyList<CalComServiceItem> services = status == CalendarStatus.Connected
            ? [.. Offered(settings!).Select(eventType => new CalComServiceItem(eventType.Id, eventType.Name, eventType.DurationMinutes, eventType.BookingUrl))]
            : [];
        return new CalComStatusResponse(status, services);
    }

    /// <summary>The service's public booking page, where the customer picks their own time. Cal.com has no one-time
    /// links, so it's always the permanent page.</summary>
    public async Task<BookingLinkResponse> CreateLinkAsync(string workspaceId, string optionId, CancellationToken ct)
    {
        CalComStoredEventType eventType = await FindOptionAsync(workspaceId, optionId, ct);
        logger.LogInformation("Cal.com booking link shared. WorkspaceId={WorkspaceId} EventTypeId={EventTypeId}", workspaceId, eventType.Id);
        return new BookingLinkResponse(eventType.BookingUrl, eventType.Name, false);
    }

    /// <summary>A service the owner offers, on a connected Cal.com. Throws ValidationException when Cal.com can't be
    /// used and NotFoundException for an option it doesn't offer.</summary>
    private async Task<CalComStoredEventType> FindOptionAsync(string workspaceId, string optionId, CancellationToken ct)
    {
        (ToolConnection? connection, CalComConnectionSettings? settings) = await FindAsync(workspaceId, ct);
        if (connection is not { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } || settings is not { Pending: false })
        {
            throw new ValidationException(NotConnected);
        }

        return Offered(settings).FirstOrDefault(eventType => eventType.Id == optionId?.Trim())
            ?? throw new NotFoundException(OptionNotFound);
    }

    private static IEnumerable<CalComStoredEventType> Offered(CalComConnectionSettings settings) =>
        settings.EventTypes.Where(eventType => !eventType.Hidden && Uri.TryCreate(eventType.BookingUrl, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps);

    private async Task<(ToolConnection? Connection, CalComConnectionSettings? Settings)> FindAsync(string workspaceId, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> all = await connections.GetByWorkspaceAsync(workspaceId, ct);
        ToolConnection? connection = all.FirstOrDefault(c => c.ToolId == ToolCatalog.CalCom);
        return (connection, connection is null ? null : CalComConnectionSettings.TryParse(connection.SettingsJson));
    }
}
