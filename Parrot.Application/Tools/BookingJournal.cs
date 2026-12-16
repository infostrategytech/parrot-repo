using System.Globalization;
using Parrot.Application.Audit;
using Parrot.Application.Conversations;
using Parrot.Application.Logging;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// The steps every booking tool takes the same way around its own call: the conversation must be the workspace's, an
/// appointment is found only through the tool that booked it, and each change leaves the team a note on the
/// conversation and a line in the audit trail. A tool keeps only what's its own: its call, its rules, its metrics.
/// </summary>
public sealed class BookingJournal(
    ICalendarEventRepository events,
    IWorkspaceConnectionDirectory channels,
    IConversationNoteStore notes,
    IAppLogger<BookingJournal> logger,
    IAuditTrail? audit = null)
{
    // Same words as the inbox's own check, so a conversation or appointment that isn't the workspace's reads like one
    // that doesn't exist, whichever tool is asked.
    public const string ConversationNotFound = "Conversation not found.";
    public const string EventNotFound = "Calendar event not found.";
    public const string AlreadyCancelled = "This appointment has already been cancelled.";
    public const int MaxSender = 256;

    /// <summary>The customer in one of the workspace's conversations. Throws NotFoundException for a conversation
    /// that isn't the workspace's, and for a sender no conversation could have.</summary>
    public async Task<string> GetCustomerAsync(string workspaceId, Guid channelConnectionId, string? sender)
    {
        string customer = sender?.Trim() ?? string.Empty;
        if (customer.Length is 0 or > MaxSender || !(await channels.ListAsync(workspaceId)).Any(channel => channel.Id == channelConnectionId))
        {
            throw new NotFoundException(ConversationNotFound);
        }

        return customer;
    }

    /// <summary>The workspace's appointment booked through toolId, or null. Appointments from before tools were
    /// recorded on them are Google Calendar's. Another tool's, or another workspace's, reads like none.</summary>
    public async Task<CalendarEvent?> FindAsync(string workspaceId, Guid id, string toolId, CancellationToken ct) =>
        await events.FindAsync(workspaceId, id, ct) is { } found && (found.ToolId ?? ToolCatalog.GoogleCalendar) == toolId ? found : null;

    /// <summary>Tells the team it's booked: "{what}: {title}, {when}", with the link when there is one.</summary>
    public async Task BookedAsync(string workspaceId, CalendarEvent row, string? userId, string authorName, string what, CancellationToken ct)
    {
        string when = When(row);
        await AddNoteAsync(workspaceId, row, $"{what}: {row.Title}, {when}" + LinkLine(row.Link), userId, authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, AuditActions.BookingCreated, row.Title, when, ct: ct);
        }
    }

    public async Task CancelledAsync(string workspaceId, CalendarEvent row, string? userId, string authorName, CancellationToken ct)
    {
        string when = When(row);
        await AddNoteAsync(workspaceId, row, $"Cancelled appointment: {row.Title}, {when}", userId, authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, AuditActions.BookingCancelled, row.Title, when, ct: ct);
        }
    }

    /// <summary>Tells the team it moved: "{what}: {title}, moved to {when}". was is When(row) from before the move;
    /// link is added when the tool gives a new one.</summary>
    public async Task RescheduledAsync(
        string workspaceId, CalendarEvent row, string was, string? userId, string authorName, string what, string? link, CancellationToken ct)
    {
        string now = When(row);
        await AddNoteAsync(workspaceId, row, $"{what}: {row.Title}, moved to {now}" + LinkLine(link), userId, authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, AuditActions.BookingRescheduled, row.Title, now, [new AuditChange("Time", was, now)], ct);
        }
    }

    /// <summary>When it is, in its own time zone: "Mon 1 Jun 2026, 10:00–11:00 (Africa/Lagos)". UTC when the zone
    /// is gone.</summary>
    public static string When(CalendarEvent row)
    {
        try
        {
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(row.TimeZone);
            DateTime start = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(row.StartsAt, DateTimeKind.Utc), zone);
            DateTime end = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(row.EndsAt, DateTimeKind.Utc), zone);
            return string.Create(CultureInfo.InvariantCulture, $"{start:ddd d MMM yyyy, HH:mm}–{end:HH:mm} ({row.TimeZone})");
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{row.StartsAt:ddd d MMM yyyy, HH:mm}–{row.EndsAt:HH:mm} UTC ({row.TimeZone})");
        }
    }

    private static string LinkLine(string? link) => link is null ? string.Empty : $"\n{link}";

    // Best effort: the booking is made and recorded, so a missing note only means the team doesn't see the line.
    private async Task AddNoteAsync(string workspaceId, CalendarEvent row, string text, string? userId, string authorName, CancellationToken ct)
    {
        try
        {
            await notes.AddAsync(workspaceId, row.ChannelConnectionId, row.CustomerSender, text, userId ?? string.Empty, authorName, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Booking changed but its note wasn't added. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, row.Id);
        }
    }
}
