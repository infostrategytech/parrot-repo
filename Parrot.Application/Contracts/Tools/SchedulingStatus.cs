using Parrot.Application.Contracts.CalendarEvents;

namespace Parrot.Application.Contracts.Tools;

/// <summary>Whether a booking tool can be used now. AllowOverlappingAppointments: Google Calendar only, whether the
/// workspace turned off its overlap guard; null for other tools.</summary>
public sealed record SchedulingStatus(CalendarStatus Status, bool? AllowOverlappingAppointments = null);
