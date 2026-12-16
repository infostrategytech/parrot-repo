using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// Calendly booking links for a workspace. The workspace is always the caller's session's. A connected connection
/// that belongs to another workspace reads exactly like one that doesn't exist.
/// </summary>
public sealed class BookingLinkService(
    IToolConnectionRepository connections,
    ICalendlyAccessTokens tokens,
    ICalendlyClient calendly,
    IAppLogger<BookingLinkService> logger) : IBookingLinks
{
    public const string NotConnected = "Calendly is not connected for this workspace.";
    public const string Reconnect = "Calendly needs reconnecting. The owner can reconnect it on the Tools page.";
    public const string EventTypeNotFound = "Event type not found.";

    public string ToolId => ToolCatalog.Calendly;

    // Unlike GetStatusAsync, which the Tools page reads, an agent is told when Calendly needs reconnecting.
    async Task<SchedulingStatus> ISchedulingProvider.GetStatusAsync(string workspaceId, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> all = await connections.GetByWorkspaceAsync(workspaceId, ct);
        if (all.Any(c => c.ToolId == ToolCatalog.Calendly && c.Status == ToolConnectionStatus.NeedsAttention))
        {
            return new SchedulingStatus(CalendarStatus.NeedsAttention);
        }

        return new SchedulingStatus((await GetStatusAsync(workspaceId, ct)).Connected ? CalendarStatus.Connected : CalendarStatus.NotConnected);
    }

    /// <summary>The event types customers can book. Hidden ones are left out: Calendly keeps those off the
    /// owner's public page.</summary>
    async Task<IReadOnlyList<BookingOption>> IBookingLinks.GetOptionsAsync(string workspaceId, CancellationToken ct)
    {
        CalendlyStatusResponse response = await GetStatusAsync(workspaceId, ct);
        if (!response.Connected)
        {
            SchedulingStatus status = await ((ISchedulingProvider)this).GetStatusAsync(workspaceId, ct);
            throw new ValidationException(status.Status == CalendarStatus.NeedsAttention ? Reconnect : NotConnected);
        }

        return [.. response.EventTypes.Where(e => !e.Hidden).Select(e => new BookingOption(e.Uri, e.Name, e.DurationMinutes))];
    }

    Task<BookingLinkResponse> IBookingLinks.CreateLinkAsync(string workspaceId, string optionId, CancellationToken ct) =>
        CreateAsync(workspaceId, optionId, ct);

    /// <summary>Returns the workspace's Calendly connection status and its configured event types.</summary>
    public async Task<CalendlyStatusResponse> GetStatusAsync(string workspaceId, CancellationToken ct)
    {
        ToolConnection? connection = await FindActiveCalendlyAsync(workspaceId, ct);
        if (connection is null)
        {
            logger.LogInformation(
                "Calendly status: not connected. WorkspaceId={WorkspaceId}",
                workspaceId);
            return new CalendlyStatusResponse(false, false, []);
        }

        CalendlyConnectionSettings? settings = CalendlyConnectionSettings.TryParse(connection.SettingsJson);
        if (settings is null || settings.Pending)
        {
            logger.LogInformation(
                "Calendly status: connection exists but setup is not complete (Pending={Pending} SettingsPresent={SettingsPresent}). WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}",
                settings?.Pending ?? false,
                settings is not null,
                workspaceId,
                connection.Id);
            return new CalendlyStatusResponse(false, false, []);
        }

        List<CalendlyEventTypeItem> items = [.. settings.EventTypes.Select(e => new CalendlyEventTypeItem(
            e.Uri, e.Name, e.DurationMinutes, e.SchedulingUrl, e.Hidden, e.Paid))];

        return new CalendlyStatusResponse(true, settings.BooksInChat, items);
    }

    /// <summary>Creates a one-time Calendly scheduling link for the given event type. Falls back to the permanent
    /// scheduling URL when the workspace's plan does not support one-time links.</summary>
    public async Task<BookingLinkResponse> CreateAsync(string workspaceId, string eventTypeUri, CancellationToken ct)
    {
        ToolConnection connection = await FindActiveCalendlyAsync(workspaceId, ct)
            ?? throw new ValidationException(NotConnected);

        CalendlyConnectionSettings? settings = CalendlyConnectionSettings.TryParse(connection.SettingsJson);
        CalendlyStoredEventType? eventType = settings?.EventTypes.FirstOrDefault(e => e.Uri == eventTypeUri);
        if (eventType is null)
        {
            throw new NotFoundException(EventTypeNotFound);
        }

        string accessToken;
        try
        {
            accessToken = await tokens.GetAsync(connection, ct);
        }
        catch (CalendlyAccessRevokedException)
        {
            await connections.TryMarkNeedsAttentionAsync(workspaceId, connection.Id, DateTime.UtcNow, ct);
            logger.LogWarning(
                "Calendly access revoked while creating booking link. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}",
                workspaceId,
                connection.Id);
            throw new ValidationException(NotConnected);
        }

        try
        {
            CalendlySchedulingLink link = await calendly.CreateSchedulingLinkAsync(accessToken, eventTypeUri, ct);
            return new BookingLinkResponse(link.BookingUrl, eventType.Name, true);
        }
        catch (CalendlyException ex) when (ex.Failure == CalendlyFailure.PlanNotSupported)
        {
            logger.LogInformation(
                "Calendly plan does not support scheduling links; using scheduling URL. WorkspaceId={WorkspaceId} EventType={EventType}",
                workspaceId,
                eventType.Name);
            return new BookingLinkResponse(eventType.SchedulingUrl, eventType.Name, false);
        }
        catch (CalendlyException ex) when (ex.Failure == CalendlyFailure.TokenRejected)
        {
            tokens.Forget(connection);
            await connections.TryMarkNeedsAttentionAsync(workspaceId, connection.Id, DateTime.UtcNow, ct);
            logger.LogWarning(
                "Calendly token rejected while creating booking link. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}",
                workspaceId,
                connection.Id);
            throw new ValidationException(NotConnected);
        }
    }

    private async Task<ToolConnection?> FindActiveCalendlyAsync(string workspaceId, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> all = await connections.GetByWorkspaceAsync(workspaceId, ct);
        return all.FirstOrDefault(c =>
            c.ToolId == ToolCatalog.Calendly &&
            c.Status == ToolConnectionStatus.Connected);
    }
}
