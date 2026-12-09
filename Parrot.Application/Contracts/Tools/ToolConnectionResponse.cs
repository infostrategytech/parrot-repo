using Parrot.Domain.Entities;

namespace Parrot.Application.Contracts.Tools;

/// <summary>A connected tool. Granted: the action ids the provider allowed. Credentials never leave the server.
/// BooksInChat: the account plan allows in-chat booking (meaningful for Calendly; false for other tools).
/// SettingsJson: tool-specific configuration as opaque JSON (Calendly event types; null for Google Calendar).
/// AllowDoubleBooking: Google Calendar only — when true, the booking guard is bypassed so overlapping events are allowed.</summary>
public sealed record ToolConnectionResponse(
    Guid Id,
    string ToolId,
    string? AccountName,
    IReadOnlyList<string> Granted,
    ToolConnectionStatus Status,
    DateTime? ConnectedAt,
    int Revision,
    bool BooksInChat = false,
    string? SettingsJson = null,
    bool AllowDoubleBooking = false);
