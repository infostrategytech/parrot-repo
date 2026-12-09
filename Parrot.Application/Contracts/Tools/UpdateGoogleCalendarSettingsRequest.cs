namespace Parrot.Application.Contracts.Tools;

/// <summary>Google Calendar-specific settings that can be changed on an already-connected tool.</summary>
public sealed record UpdateGoogleCalendarSettingsRequest(bool AllowDoubleBooking);
